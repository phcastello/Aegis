// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Aegis.Application.Common;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

public abstract class MemoryToolBase(MemoryService service) : IAegisTool
{
    protected MemoryService Service => service;
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement ParametersSchema { get; }
    protected static JsonElement Schema(string json) => JsonSerializer.Deserialize<JsonElement>(json);
    protected static AegisToolResult Ok(object data) => new(true, JsonSerializer.Serialize(data, JsonOptions));
    protected static object View(MemoryRecord record) => new { memoryId = record.Id, content = record.Content, status = record.Status.ToString(), validFrom = record.ValidFrom, validUntil = record.ValidUntil,
        mode = record.Mode?.ToString(), certainty = record.Certainty?.ToString(), timeText = record.TimeText };
    protected static DateTimeOffset? Instant(string? input)
    {
        if (input is null) return null;
        if (!Regex.IsMatch(input, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant) ||
            !DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
            throw new ArgumentException("Use RFC3339 com offset explícito em validFrom/validUntil.");
        return instant.ToUniversalTime();
    }
    public async Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments.ValueKind != JsonValueKind.Object || arguments.EnumerateObject().Any(x => !ParametersSchema.GetProperty("properties").TryGetProperty(x.Name, out _)))
                throw new ArgumentException("Parâmetros inválidos.");
            if (ParametersSchema.GetProperty("required").EnumerateArray().Any(x => !arguments.TryGetProperty(x.GetString()!, out var value) || value.ValueKind == JsonValueKind.Null))
                throw new ArgumentException("Faltam parâmetros obrigatórios.");
            return await RunAsync(arguments, context, cancellationToken);
        }
        catch (MemoryException e) { return new(false, JsonSerializer.Serialize(new { error = e.Code, message = e.Message }), e.Code); }
        catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException or FormatException)
        { return new(false, JsonSerializer.Serialize(new { error = "invalid_tool_arguments", message = e.Message }), "invalid_tool_arguments"); }
    }
    protected abstract Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct);
}

public sealed class MemoryRememberTool(MemoryService service) : MemoryToolBase(service)
{
    public override string Name => "memory_remember";
    public override string Description => "Guarda conhecimento persistente somente quando o usuário pede claramente para lembrar/guardar uma informação. Não use para declaração casual nem para comandos operacionais, lembretes temporais/geográficos, eventos do Calendar, RAM, cache ou memória virtual. Lembrar uma tarefa é criar um lembrete, não guardar um fato. Hábitos e preferências explicitamente solicitados como memória continuam elegíveis. Cria imediatamente, sem nova confirmação. content é uma frase canônica fiel ao pedido; pode tratar de qualquer pessoa, projeto ou entidade. Não forneça IDs de origem.";
    public override JsonElement ParametersSchema => Service.ClaimsEnabled ? ClaimsSchema : LegacySchema;
    private static readonly JsonElement ClaimsSchema = Schema("""{"type":"object","properties":{"content":{"type":"string","minLength":1,"maxLength":2000},"mode":{"type":"string","enum":["actual","intended"],"description":"intended para plano ou acontecimento que ainda vai ocorrer; actual é o padrão."},"timeText":{"type":"string","maxLength":200,"description":"Quando, em palavras que se entendam daqui a um ano (março de 2027), se foi dito."},"validFrom":{"type":"string","description":"Opcional; RFC3339 com offset, apenas se o usuário explicitou validade."},"validUntil":{"type":"string","description":"Opcional; RFC3339 com offset, apenas se o usuário explicitou validade."}},"required":["content"],"additionalProperties":false}""");
    private static readonly JsonElement LegacySchema = Schema("""{"type":"object","properties":{"content":{"type":"string","minLength":1,"maxLength":2000},"validFrom":{"type":"string","description":"Opcional; RFC3339 com offset, apenas se o usuário explicitou validade."},"validUntil":{"type":"string","description":"Opcional; RFC3339 com offset, apenas se o usuário explicitou validade."}},"required":["content"],"additionalProperties":false}""");
    protected override async Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct)
    {
        var a = args.Deserialize<Arguments>(JsonOptions)!;
        var (record, deduplicated) = await Service.RememberAsync(a.Content, Instant(a.ValidFrom), Instant(a.ValidUntil), context, ct,
            a.Mode switch { null or "actual" => MemoryMode.Actual, "intended" => MemoryMode.Intended, _ => throw new ArgumentException("mode deve ser actual ou intended.") }, a.TimeText);
        return Ok(new { memory = View(record), deduplicated });
    }
    private sealed record Arguments(string Content, string? ValidFrom = null, string? ValidUntil = null, string? Mode = null, string? TimeText = null);
}

public sealed class MemorySearchTool(MemoryService service, MemoryClaimRetriever? claims = null, MemoryAutomaticOptions? automatic = null) : MemoryToolBase(service)
{
    // Flag off (claims disabled or no retriever) keeps the legacy schema, description and handler exactly.
    private readonly bool claimsOn = claims is not null && automatic?.ClaimsEnabled == true;
    public override string Name => "memory_search";
    public override string Description => claimsOn
        ? "Busca a memória do proprietário sobre pessoas, lugares, coisas e projetos. Retorna status (found, not_found, conflict ou failed) e linhas com quem disse, certeza, período e data da última confirmação. conflict indica nomes iguais de entidades diferentes: pergunte qual. Use about para o alvo; when e knownAt para perguntas sobre o passado."
        : "Busca conhecimento persistente com memória semântica e relações relevantes. Use para perguntas sobre fatos lembrados, inclusive históricos; asOf é opcional em RFC3339 com offset quando o usuário especifica um instante passado. Retorna conhecimento canônico válido naquele instante e referências temporárias para correção/esquecimento. Para comparar o presente com um instante passado, faça consultas separadas: uma atual e outra com asOf no instante passado. Não conclua que um fato histórico está ausente apenas porque ele não apareceu na consulta atual. Não busca RAM, cache, Calendar, Gmail nem lembretes.";
    public override JsonElement ParametersSchema => claimsOn ? Schema("""{"type":"object","properties":{"query":{"type":"string","minLength":1,"maxLength":200,"description":"Termo ou reformulação da busca."},"limit":{"type":"integer","minimum":1,"maximum":30},"about":{"type":"string","maxLength":200,"description":"owner para o proprietário, nome de uma pessoa ou coisa, ou omitido."},"when":{"type":"string","description":"Opcional; RFC3339 com offset: instante em que o fato deve valer."},"knownAt":{"type":"string","description":"Opcional; RFC3339 com offset: instante em que a Aegis já deveria saber."}},"required":["query"],"additionalProperties":false}""")
        : Schema("""{"type":"object","properties":{"query":{"type":"string","minLength":1,"maxLength":200},"limit":{"type":"integer","minimum":1,"maximum":30},"asOf":{"type":"string","description":"Opcional: instante histórico RFC3339 com offset."}},"required":["query"],"additionalProperties":false}""");
    protected override async Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct)
    {
        if (claimsOn) return await RunClaimsAsync(args, context, ct);
        var a = args.Deserialize<Arguments>(JsonOptions)!;
        var asOf = Instant(a.AsOf);
        var userQuestion = context.UserContent.Trim();
        var useOriginalQuestion = userQuestion.Length is > 0 and <= 200;
        var result = await Service.SearchHybridAsync(useOriginalQuestion ? userQuestion : a.Query,
            a.Limit, asOf, context.ConversationId, ct);
        // A model-formulated query can be broader than the user's actual question. For a
        // concrete question, keep the original wording as the relevance anchor. Anaphoric
        // questions can still fall back to the model's resolved query when it found nothing.
        if (useOriginalQuestion && result.Memories.Count == 0 && result.Paths.Count == 0 &&
            !string.Equals(userQuestion, a.Query, StringComparison.OrdinalIgnoreCase))
            result = await Service.SearchHybridAsync(a.Query, a.Limit, asOf, context.ConversationId, ct);
        var relationItems = result.Paths.SelectMany(x => x.Relations.Select(r => new
        {
            id = r.Id,
            subject = x.Entities.First(e => e.Id == r.SubjectEntityId).CanonicalName,
            predicate = r.Predicate,
            @object = x.Entities.First(e => e.Id == r.ObjectEntityId).CanonicalName,
            r.ValidFrom, r.ValidUntil
        })).DistinctBy(x => (x.subject, x.predicate, x.@object, x.ValidFrom, x.ValidUntil))
            .Take(a.Limit).ToArray();
        var response = Ok(new { memories = result.Memories.Select((record, i) => new { position = i + 1, memory = View(record) }),
            relations = relationItems.Select(x => new { x.subject, x.predicate, x.@object, x.ValidFrom, x.ValidUntil }),
            corrections = (result.Corrections ?? []).Select(x => new
                { incorrectStatement = x.IncorrectContent, correctedStatement = x.ReplacementContent,
                    meaning = "A declaração antiga era incorreta; não foi um fato histórico verdadeiro." }),
            searchMode = result.Mode });
        await Service.RecordConsultedAsync(context, result.Memories.Select(x => x.Id).ToArray(),
            relationItems.Select(x => x.id).ToArray(), ct);
        return response;
    }
    private sealed record Arguments(string Query, int Limit = MemoryService.DefaultSearchLimit, string? AsOf = null);

    // The owner's own words and the model's reformulation are searched together; they are data, not a single seed.
    private async Task<AegisToolResult> RunClaimsAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct)
    {
        var a = args.Deserialize<ClaimArguments>(JsonOptions)!;
        if (a.Limit is < 1 or > MemoryService.MaxSearchLimit) throw new ArgumentException("limit deve estar entre 1 e 30.");
        var question = context.UserContent.Trim();
        var texts = (question.Length is > 0 and <= 200 ? new[] { question, a.Query } : new[] { a.Query }).Distinct().ToArray();
        var result = await claims!.SearchAsync(new(texts, [], a.About, Instant(a.When), Instant(a.KnownAt), a.Limit, 4000), ct);
        await Service.ObserveClaimsAsync(context, result.Items.Select(x => x.Id).ToArray(), ct);
        await Service.RecordConsultedAsync(context, result.Items.Select(x => x.Id).ToArray(), Array.Empty<Guid>(), ct);
        return Ok(new
        {
            status = result.Status,
            memories = result.Items.Select((x, i) => new { position = i + 1, memoryId = x.Id, line = x.Line }),
            homonyms = result.Homonyms,
            semanticSearchFailed = result.SemanticFailed
        });
    }

    private sealed record ClaimArguments(string Query, int Limit = MemoryService.DefaultSearchLimit, string? About = null, string? When = null, string? KnownAt = null);
}

public sealed class MemoryUpdateTool(MemoryService service) : MemoryToolBase(service)
{
    // Flag off keeps the legacy schema, description and handler exactly.
    private static readonly JsonElement LegacySchema = Schema("""{"type":"object","properties":{"memoryId":{"type":"string"},"content":{"type":"string","minLength":1,"maxLength":2000},"validFrom":{"type":"string"},"validUntil":{"type":"string"}},"required":["memoryId","content"],"additionalProperties":false}""");
    private static readonly JsonElement ClaimsSchema = Schema("""{"type":"object","properties":{"memoryId":{"type":"string"},"content":{"type":"string","minLength":1,"maxLength":2000},"validFrom":{"type":"string","description":"Opcional; RFC3339 com offset."},"validUntil":{"type":"string","description":"Opcional; RFC3339 com offset."},"people":{"type":"array","maxItems":10,"description":"Conjunto completo das outras pessoas ou coisas de que a memória trata, sem o proprietário.","items":{"type":"object","properties":{"name":{"type":"string","minLength":1,"maxLength":200},"entityId":{"type":"string"},"role":{"type":"string","maxLength":40}},"required":["name"],"additionalProperties":false}},"mode":{"type":"string","enum":["actual","intended"],"description":"intended também reabre plano encerrado por engano ou retomado."},"certainty":{"type":"string","enum":["firm","tentative"]},"timeText":{"type":"string","maxLength":200,"description":"Expressão de tempo como dita."},"condition":{"type":"string","maxLength":200},"change":{"type":"string","enum":["correction","update"],"description":"correction: nunca foi verdade (padrão); update: era verdade e mudou."},"reportedBy":{"type":"string","maxLength":200,"description":"Quem contou."},"basis":{"type":"string","enum":["stated","impression","reported"]}},"required":["memoryId","content"],"additionalProperties":false}""");
    public override string Name => "memory_update";
    public override string Description => Service.ClaimsEnabled
        ? "Corrige uma memória observada nesta conversa por memory_search/remember/update: texto, pessoas, certeza, plano, fato ou datas. Para correção sobre quem, envie people com todas as pessoas. Só afirme o que changed e after mostram. related lista memórias da mesma conversa que podem ter o mesmo erro: corrija só as que a fala do proprietário abrange, nunca troque uma pessoa por outra em todas. Não execute correções em lote."
        : "Corrige uma memória específica mediante pedido do usuário. Requer memoryId real observado nesta conversa por memory_search/remember/update, nunca inventado; consulte primeiro e pergunte se houver ambiguidade. Substitui por nova memória, preservando histórico. Não execute correções em lote.";
    public override JsonElement ParametersSchema => Service.ClaimsEnabled ? ClaimsSchema : LegacySchema;
    protected override async Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct)
    {
        var a = args.Deserialize<Arguments>(JsonOptions)!;
        if (!Service.ClaimsEnabled)
            return Ok(new { memory = View(await Service.UpdateAsync(a.MemoryId, a.Content, Instant(a.ValidFrom), Instant(a.ValidUntil), context, ct)) });
        if (a.People is { Count: > 10 }) throw new ArgumentException("people aceita no máximo 10 pessoas.");
        var input = new MemoryClaimCorrectionInput(
            a.People?.Select(p => new MemoryClaimPerson(p.Name, p.EntityId is null ? null : Guid.Parse(p.EntityId), p.Role)).ToArray(),
            Instant(a.ValidFrom), Instant(a.ValidUntil), Parse<MemoryMode>(a.Mode), Parse<MemoryCertainty>(a.Certainty), a.TimeText, a.Condition,
            a.Change switch { null or "correction" => false, "update" => true, _ => throw new ArgumentException("change deve ser correction ou update.") },
            a.ReportedBy, Parse<MemoryBasis>(a.Basis));
        var result = await Service.CorrectClaimAsync(a.MemoryId, a.Content, input, context, ct);
        return result.Status switch
        {
            "ambiguous" => new AegisToolResult(false, JsonSerializer.Serialize(new { error = "memory_identity_ambiguous",
                message = "Mais de uma entidade tem esse nome. Pergunte ao proprietário qual é e repita com entityId em people.",
                candidates = result.Candidates }, JsonOptions), "memory_identity_ambiguous"),
            "unchanged" => Ok(new { status = "unchanged", memory = View(result.Memory) }),
            _ => Ok(new { status = "corrected",
                before = new { content = result.Before.Content, people = result.BeforePeople },
                memory = View(result.Memory),
                after = new { people = result.AfterPeople },
                changed = result.Changed,
                relationsKept = result.RelationsKept,
                relationsDropped = result.RelationsDropped,
                related = result.Related.Select(r => new { memoryId = r.Id, content = r.Content }) }),
        };
    }
    private static T? Parse<T>(string? value) where T : struct, Enum =>
        value is null ? null : Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new ArgumentException($"Valor inválido: {value}.");
    private sealed record PersonArguments(string Name, string? EntityId = null, string? Role = null);
    private sealed record Arguments(Guid MemoryId, string Content, string? ValidFrom = null, string? ValidUntil = null, List<PersonArguments>? People = null,
        string? Mode = null, string? Certainty = null, string? TimeText = null, string? Condition = null, string? Change = null, string? ReportedBy = null, string? Basis = null);
}

public sealed class MemoryForgetTool(MemoryService service) : MemoryToolBase(service)
{
    public override string Name => "memory_forget";
    public override string Description => "Esquece uma única memória específica observada nesta conversa por memory_search/remember/update. Requer memoryId real, nunca inventado. Consulte primeiro e pergunte quando o alvo for ambíguo. Não execute pedidos amplos como 'esquece tudo sobre mim' nesta etapa.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"memoryId":{"type":"string"}},"required":["memoryId"],"additionalProperties":false}""");
    protected override async Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct) =>
        Ok(new { memory = View(await Service.ForgetAsync(args.GetProperty("memoryId").GetGuid(), context, ct)) });
}

// Section 8, flag on only (registered by the infrastructure when AEGIS_MEMORY_CLAIMS_ENABLED is true).
public abstract class MemoryEntityToolBase(MemoryService service) : MemoryToolBase(service)
{
    // One entity from a name or an id. Ambiguous names return only the name, the type and a count, never the content.
    protected async Task<(MemoryEntity? Entity, AegisToolResult? Answer)> ResolveAsync(string? name, string? entityId, CancellationToken ct)
    {
        MemoryEntity? entity;
        if (entityId is not null) entity = await Service.FindEntityAsync(Guid.Parse(entityId), ct);
        else
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Informe o nome ou o entityId.");
            var found = await Service.FindEntitiesByNameAsync(name, ct);
            if (found.Count > 1)
            {
                var candidates = new List<object>();
                foreach (var e in found)
                    candidates.Add(new { entityId = e.Id, name = e.CanonicalName, type = e.EntityType, claims = (await Service.MeasureForgetReachAsync(e.Id, ct)).ClaimIds.Count });
                return (null, Ok(new { status = "ambiguous", candidates, instruction = "Pergunte qual deles. Nada foi alterado." }));
            }
            entity = found.FirstOrDefault();
        }
        if (entity is null || entity.RetiredAt is not null || entity.MergedIntoId is not null) throw new MemoryException("memory_entity_not_found", "Entidade não encontrada.");
        if (entity.IsOwner) throw new MemoryException("memory_entity_is_owner", "Não se aplica ao próprio proprietário.");
        return (entity, null);
    }
}

public sealed class MemoryForgetEntityTool(MemoryService service, IAegisDbContext db, TimeProvider clock) : MemoryEntityToolBase(service)
{
    private static readonly TimeSpan Validity = TimeSpan.FromMinutes(10);
    // Shortcut: the key lives in memory, so a restart invalidates open confirmations and the owner is asked again. Upgrade: persist it if that ever annoys.
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    public override string Name => "memory_forget_entity";
    public override string Description => "Esquece tudo sobre uma pessoa ou coisa (nome ou entityId). Passo 1, só com name ou entityId: não altera nada e devolve o alcance e uma confirmation. Diga o alcance ao proprietário e pergunte. Passo 2, só depois que ele aceitar em uma mensagem posterior: chame de novo com o mesmo entityId e a confirmation. Nome ambíguo devolve candidatos; pergunte qual. Nunca invente a confirmation.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"name":{"type":"string","maxLength":200},"entityId":{"type":"string"},"confirmation":{"type":"string","maxLength":200}},"required":[],"additionalProperties":false}""");
    protected override async Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct)
    {
        var a = args.Deserialize<Arguments>(JsonOptions)!;
        var (entity, answer) = await ResolveAsync(a.Name, a.EntityId, ct);
        if (answer is not null) return answer;
        var reach = await Service.MeasureForgetReachAsync(entity!.Id, ct);
        var setHash = reach.SetHash(entity.Id);
        var now = clock.GetUtcNow();
        if (a.Confirmation is not null && TryOpen(a.Confirmation, setHash, now, out var preparedAt))
        {
            if (!await PendingActionGuard.HasValidUserMessageAsync(db, context, preparedAt, ct))
                throw new MemoryException("confirmation_required", "O alcance precisa ser apresentado e aceito pelo proprietário em uma mensagem posterior.");
            return Ok(new { status = "forgotten", claims = await Service.ForgetEntityAsync(entity.Id, context, ct) });
        }
        var stamp = now.ToUnixTimeMilliseconds();
        return Ok(new
        {
            status = a.Confirmation is null ? "needs_confirmation" : "reach_changed_ask_again",
            entityId = entity.Id, name = entity.CanonicalName,
            claims = reach.ClaimIds.Count, links = reach.RelationIds.Count, sharedWithOthers = reach.Shared,
            confirmation = $"{stamp}.{Sign(setHash, stamp)}",
            instruction = "Nada foi apagado. Diga o alcance e pergunte. Só execute depois que o proprietário aceitar em uma mensagem posterior."
        });
    }
    private static string Sign(string setHash, long stamp) => Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(setHash + "|" + stamp)));
    // Valid only for the same set, within the validity window; a changed set or an expired one asks again.
    private static bool TryOpen(string confirmation, string setHash, DateTimeOffset now, out DateTimeOffset preparedAt)
    {
        preparedAt = default;
        var parts = confirmation.Split('.');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var stamp)) return false;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(Sign(setHash, stamp)))) return false;
        preparedAt = DateTimeOffset.FromUnixTimeMilliseconds(stamp);
        return now - preparedAt <= Validity;
    }
    private sealed record Arguments(string? Name = null, string? EntityId = null, string? Confirmation = null);
}

public sealed class MemoryRestrictEntityTool(MemoryService service) : MemoryEntityToolBase(service)
{
    public override string Name => "memory_restrict_entity";
    public override string Description => "Restringe uma pessoa ou coisa (nome ou entityId). mode do_not_learn: não aprender mais sobre ela. do_not_mention: não puxar o assunto por conta própria; pergunta direta do proprietário continua respondida. lift: remove as duas restrições. Nome ambíguo devolve candidatos; pergunte qual.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"name":{"type":"string","maxLength":200},"entityId":{"type":"string"},"mode":{"type":"string","enum":["do_not_learn","do_not_mention","lift"]}},"required":["mode"],"additionalProperties":false}""");
    protected override async Task<AegisToolResult> RunAsync(JsonElement args, ToolExecutionContext context, CancellationToken ct)
    {
        var a = args.Deserialize<Arguments>(JsonOptions)!;
        var (entity, answer) = await ResolveAsync(a.Name, a.EntityId, ct);
        if (answer is not null) return answer;
        switch (a.Mode)
        {
            case "do_not_learn": await Service.RestrictEntityAsync(MemoryRestrictionKind.DoNotLearn, entity!.Id, ct); break;
            case "do_not_mention": await Service.RestrictEntityAsync(MemoryRestrictionKind.DoNotMention, entity!.Id, ct); break;
            case "lift": return Ok(new { status = "lifted", removed = await Service.LiftEntityRestrictionsAsync(entity!.Id, ct) });
            default: throw new ArgumentException("mode inválido.");
        }
        return Ok(new { status = "restricted", mode = a.Mode, name = entity!.CanonicalName });
    }
    private sealed record Arguments(string Mode, string? Name = null, string? EntityId = null);
}
