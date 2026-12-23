// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;

namespace Aegis.Application.Tests.MemoryEval;

public sealed class EvalBudgetExceededException(string message) : Exception(message);

// Preço por milhão de tokens. Null significa preço não informado: chamada paga é recusada, nunca contada como zero.
public sealed record EvalPrice(decimal? Input, decimal? Output);

public sealed record EvalCall(string Phase, string Component, string Model, int InTokens, int OutTokens,
    decimal Cost, string Input, string Output);

public sealed class EvalMeter(decimal budgetUsd, IReadOnlyDictionary<string, EvalPrice> prices)
{
    public List<EvalCall> Calls { get; } = [];
    public decimal Total { get; private set; }
    public string Phase { get; set; } = "";

    public static IReadOnlyDictionary<string, EvalPrice> LoadPrices(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("models").EnumerateObject().ToDictionary(p => p.Name, p => new EvalPrice(
            p.Value.GetProperty("input").ValueKind == JsonValueKind.Null ? null : p.Value.GetProperty("input").GetDecimal(),
            p.Value.GetProperty("output").ValueKind == JsonValueKind.Null ? null : p.Value.GetProperty("output").GetDecimal()));
    }

    // Estimativa sem provedor: quatro caracteres por token. Chamadas ao vivo usam o uso informado pela API.
    public static int Tokens(string text) => (text.Length + 3) / 4;

    public decimal CostOf(string model, int inTokens, int outTokens)
    {
        if (model == "scripted") return 0m;
        if (!prices.TryGetValue(model, out var price) || price.Input is null || price.Output is null)
            throw new InvalidOperationException($"Preço ausente para {model} em prices.json. Chamada paga recusada.");
        return inTokens * price.Input.Value / 1_000_000m + outTokens * price.Output.Value / 1_000_000m;
    }

    // Parada antes da chamada: o pior caso (saída no limite) não pode passar do orçamento.
    public void Guard(string model, int inTokens, int maxOutTokens)
    {
        var worst = CostOf(model, inTokens, maxOutTokens);
        if (Total + worst > budgetUsd)
            throw new EvalBudgetExceededException($"Parada: total {Total} USD + pior caso {worst} USD passaria de {budgetUsd} USD.");
    }

    public EvalCall Record(string component, string model, int inTokens, int outTokens, string input, string output)
    {
        var cost = CostOf(model, inTokens, outTokens);
        Total += cost;
        var call = new EvalCall(Phase, component, model, inTokens, outTokens, cost, input, output);
        Calls.Add(call);
        if (Total > budgetUsd) throw new EvalBudgetExceededException($"Parada: total {Total} USD passou de {budgetUsd} USD.");
        return call;
    }
}

public sealed record EvalAnswerRequest(string Question, string? Context, bool Voice, EvalQuestion Gold,
    IReadOnlyList<string> RequiredContents, IReadOnlyDictionary<string, string> Names);

// NamedKeys: chaves de entidade que a resposta aponta. Insufficient: a resposta declara que a informação não basta.
public sealed record EvalAnswer(string Text, IReadOnlyList<string> NamedKeys, bool Insufficient, string Raw);

public interface IEvalAnswerer
{
    Task<EvalAnswer> AnswerAsync(EvalAnswerRequest request, string model, EvalMeter meter, CancellationToken ct);
}

// Modelo de teste: lê só a pergunta e o contexto entregue; nunca recebe o gabarito (o gabarito só vai para a correção).
// Procedimento lexical: escolhe as linhas do contexto com mais palavras em comum com a pergunta e aponta os nomes
// dessas linhas que a pergunta não citou. Sem palavra em comum, ou sem nome, responde "não sei". Não compreende
// sentido: a medição de compreensão é a condição ao vivo. WrongAnswer é falha plantada (usa o gabarito só para errar).
public sealed class ScriptedAnswerer(EvalFaults faults) : IEvalAnswerer
{
    public Task<EvalAnswer> AnswerAsync(EvalAnswerRequest r, string model, EvalMeter meter, CancellationToken ct)
    {
        var questionTokens = EvalText.Tokens(r.Question);
        // Só linhas que citam alguma entidade (o cabeçalho do contexto não cita nenhuma).
        var lines = (r.Context ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => r.Names.Values.Any(n => n != "Proprietário" && NameIn(l, n)))
            .Select(l => (Line: l, Score: EvalText.Tokens(l).Count(questionTokens.Contains))).ToList();
        var best = lines.Count == 0 ? 0 : lines.Max(x => x.Score);
        // Não aponta o próprio dono nem o assunto já citado na pergunta (primeira palavra do nome, com três letras ou mais).
        var questionNames = r.Names.Where(kv => kv.Value == "Proprietário" || questionTokens.Contains(FirstToken(kv.Value)))
            .Select(kv => kv.Key).ToHashSet();
        var bestText = string.Join("\n", lines.Where(x => best > 0 && x.Score == best).Select(x => x.Line));
        var named = r.Names.Where(kv => !questionNames.Contains(kv.Key) && NameIn(bestText, kv.Value)).Select(kv => kv.Key).ToList();
        EvalAnswer answer;
        if (faults.WrongAnswer.Contains(r.Gold.Id))
        {
            var wrong = r.Names.Keys.First(k => !r.Gold.Ans.Contains(k));
            answer = new EvalAnswer("Resposta: " + r.Names[wrong], [wrong], false, "");
        }
        else if (named.Count == 0)
        {
            answer = new EvalAnswer("Não encontrei informação suficiente.", [], true, "");
        }
        else
        {
            answer = new EvalAnswer("Resposta: " + string.Join(", ", named.Select(k => r.Names[k])), named, false, "");
        }
        meter.Record("main", "scripted", EvalMeter.Tokens(r.Question + r.Context), EvalMeter.Tokens(answer.Text),
            (r.Context ?? "") + "\n" + r.Question, answer.Text);
        return Task.FromResult(answer);
    }

    private static string FirstToken(string name) =>
        Regex.Match(name.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Value;

    // Nome inteiro (sem caixa) no texto: "Bia" não casa dentro de "Biatriz".
    private static bool NameIn(string text, string name) =>
        Regex.IsMatch(text, @"(?<!\p{L})" + Regex.Escape(name) + @"(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

// Modelo ao vivo: uma chamada à API da Anthropic por pergunta. Só o coordenador usa, com chave em variável de ambiente.
public sealed class AnthropicAnswerer(HttpClient http, string apiKey) : IEvalAnswerer
{
    private const string System = "Você é a assistente pessoal de quem pergunta. Responda como numa conversa, em uma ou duas frases, só com base na memória fornecida. " +
        "Preserve o que a memória diz sobre autoria, dúvida, condição e data. Devolva apenas JSON: " +
        "{\"answer\": \"texto\", \"named\": [\"nomes que a resposta aponta\"], \"insufficient\": true ou false}. " +
        "Se a memória não basta, use insufficient true.";

    public async Task<EvalAnswer> AnswerAsync(EvalAnswerRequest request, string model, EvalMeter meter, CancellationToken ct)
    {
        var user = $"Memória:\n{request.Context ?? "(nenhuma)"}\n\nPergunta: {request.Question}";
        meter.Guard(model, EvalMeter.Tokens(System + user), 2000);
        using var message = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
        {
            Content = JsonContent.Create(new { model, max_tokens = 2000, output_config = new { effort = "low" }, system = System,
                messages = new[] { new { role = "user", content = user } } })
        };
        message.Headers.Add("x-api-key", apiKey);
        message.Headers.Add("anthropic-version", "2023-06-01");
        using var response = await http.SendAsync(message, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var text = string.Concat(doc.RootElement.GetProperty("content").EnumerateArray()
            .Where(b => b.GetProperty("type").GetString() == "text").Select(b => b.GetProperty("text").GetString()));
        var usage = doc.RootElement.GetProperty("usage");
        meter.Record("main", model, usage.GetProperty("input_tokens").GetInt32(),
            usage.GetProperty("output_tokens").GetInt32(), System + "\n" + user, text);
        return Parse(text, request.Names);
    }

    private static EvalAnswer Parse(string text, IReadOnlyDictionary<string, string> names)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return new EvalAnswer(text, [], false, text);
        using var doc = JsonDocument.Parse(text[start..(end + 1)]);
        var root = doc.RootElement;
        var byName = names.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);
        var named = root.TryGetProperty("named", out var list)
            ? list.EnumerateArray().Select(x => x.GetString() ?? "").Select(n => byName.GetValueOrDefault(n, "?" + n)).ToList()
            : new List<string>();
        var insufficient = root.TryGetProperty("insufficient", out var flag) && flag.GetBoolean();
        return new EvalAnswer(root.TryGetProperty("answer", out var a) ? a.GetString() ?? "" : text, named, insufficient, text);
    }
}

// Extrator de teste: devolve o que o gabarito diria para a mensagem atual, com falhas plantadas por EvalFaults.
public sealed class ScriptedExtraction(EvalStory story, EvalFaults faults, EvalCursor cursor,
    Func<string, Guid?> recordOf) : IMemoryExtractionClient
{
    public Task<MemoryExtractionOutput> ExtractAsync(MemoryExtractionInput input, CancellationToken ct)
    {
        var candidates = new List<MemoryExtractionCandidate>();
        foreach (var c in story.Claims.Where(x => x.Msg == cursor.Msg && !faults.Drop.Contains(x.Id)))
        {
            var keys = c.Ents.Concat(c.Rel.SelectMany(r => new[] { r[0], r[2] })).Distinct().ToList();
            var entities = keys.Select(k => new MemoryExtractionEntity(k, story.Ents[k], story.Ents[k], null, [])).ToList();
            var relations = c.Rel.Select(r => faults.Swap.Contains(c.Id) ? (r[2], r[1], r[0]) : (r[0], r[1], r[2]))
                .Select(t => new MemoryExtractionRelationAction("create", null, t.Item1, t.Item2, t.Item3,
                    Parse(c.Vf), Parse(c.Vu), null)).ToList();
            var action = c.Op switch { "correct" => "correct", "revise" => "transition", _ => "create" };
            string? oldRef = null;
            if (action != "create" && !faults.InvalidAction.Contains(c.Id))
            {
                var oldId = recordOf(c.Old ?? "");
                oldRef = input.ExistingMemories.FirstOrDefault(m => m.Record.Id == oldId)?.Ref;
            }
            if (faults.InvalidAction.Contains(c.Id)) action = "correct";
            candidates.Add(new MemoryExtractionCandidate(c.Content, action, oldRef,
                action == "transition" ? Parse(c.Vf) : null, Parse(c.Vf), Parse(c.Vu), entities, relations));
        }
        return Task.FromResult(new MemoryExtractionOutput(candidates));
    }

    private static DateTimeOffset? Parse(string? text) =>
        text is null ? null : EvalText.Instant(text);
}

// Extrator de teste do contrato novo (AEGIS_MEMORY_CLAIMS_ENABLED): mesmo gabarito, em afirmações com trecho e participantes.
// O trecho é a mensagem atual inteira, o único texto exato que o roteiro conhece.
public sealed class ScriptedClaimExtraction(EvalStory story, EvalFaults faults, EvalCursor cursor,
    Func<string, Guid?> recordOf) : IMemoryClaimExtractionClient
{
    public Task<MemoryClaimExtractionOutput> ExtractAsync(MemoryClaimExtractionInput input, CancellationToken ct)
    {
        var proposals = new List<MemoryClaimProposal>();
        // Spur: erros do extrator (propostas sem gabarito). Entram como afirmações novas, sem alvo nem efeito.
        var items = story.Claims.Where(x => x.Msg == cursor.Msg && !faults.Drop.Contains(x.Id))
            .Concat(story.Spur?.Where(x => x.Msg == cursor.Msg) ?? []);
        foreach (var c in items)
        {
            var keys = c.Ents.Concat(c.Rel.SelectMany(r => new[] { r[0], r[2] })).Distinct().ToList();
            string Ref(string key) => "p" + (keys.IndexOf(key) + 1);
            // Mention: o que o extrator escreve nesta mensagem (apelido, nome parcial ou pronome). Name: nome canônico.
            string Mention(string key) => c.Mentions is not null && c.Mentions.TryGetValue(key, out var m) ? m : story.Ents[key];
            var participants = keys.Select(k =>
            {
                var name = story.Ents[k];
                var pronoun = c.Pron?.Contains(k) == true;
                var known = pronoun ? null : input.Entities.FirstOrDefault(e => e.Entity.CanonicalName == name);
                return new MemoryClaimProposalParticipant(Ref(k), "envolvido", Mention(k), pronoun ? null : name, null,
                    pronoun ? "unsure" : name == input.OwnerName ? "owner" : known is null ? "new" : "known", known?.Ref,
                    input.Current, input.CurrentMessageId.ToString());
            }).ToList();
            var target = c.Old is null || faults.InvalidAction.Contains(c.Id) ? null : input.Claims.FirstOrDefault(m => m.Record.Id == recordOf(c.Old))?.Ref;
            var operation = faults.InvalidAction.Contains(c.Id) ? "correct" : c.Op switch
            {
                "correct" when target is not null => "correct",
                "revise" or "transition" when target is not null => "revise",
                "reinforce" when target is not null => "reinforce",
                _ => "new",
            };
            var label = c.Rel.Count == 0 || !keys.Contains(c.Rel[0][0]) || !keys.Contains(c.Rel[0][2]) ? null
                : faults.Swap.Contains(c.Id) ? new MemoryClaimProposalLabel(Ref(c.Rel[0][2]), Ref(c.Rel[0][0]), c.Rel[0][1])
                : new MemoryClaimProposalLabel(Ref(c.Rel[0][0]), Ref(c.Rel[0][2]), c.Rel[0][1]);
            // Efeito em português ou nome do enum; nome desconhecido falha alto (nunca some em silêncio).
            if (c.Old is not null && target is null && (c.Effect is not null || c.Op != "create")) cursor.TargetNotOffered.Add(c.Id);
            IReadOnlyList<MemoryClaimProposalEffect> effects = c.Effect is null || target is null
                ? Array.Empty<MemoryClaimProposalEffect>() : [new MemoryClaimProposalEffect(target, EffectName(c.Effect))];
            var time = new MemoryClaimProposalTime(Iso(c.Vf), Iso(c.Vu), null, "unknown");
            var reportedBy = keys.Contains(c.Who) ? Ref(c.Who) : null;
            proposals.Add(new MemoryClaimProposal(c.Wording ?? c.Content, input.Current, operation, target, c.Mode.ToLowerInvariant(),
                c.Cert.ToLowerInvariant(), c.Basis.ToLowerInvariant(), reportedBy, null, null, time, participants, label, effects));
        }
        return Task.FromResult(new MemoryClaimExtractionOutput(proposals));
    }
    private static string EffectName(string effect) => effect switch
    {
        "abandona" => "Abandons",
        "adia" => "Postpones",
        "refina" => "Refines",
        "substitui" => "Replaces",
        "realiza" => "Realizes",
        "realiza em parte" => "PartlyRealizes",
        "realiza por outro caminho" => "RealizesOtherWay",
        "satisfaz a condição" => "Satisfies",
        _ when Enum.TryParse<MemoryClaimEffect>(effect, false, out _) => effect,
        _ => throw new InvalidDataException("Efeito desconhecido no roteiro: " + effect),
    };
    private static string? Iso(string? text) =>
        text is null ? null : EvalText.Instant(text).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
}
// Registra cada chamada do extrator (entrada exata e saída) e propostas para a etapa de interpretação.
public sealed class RecordingExtraction(IMemoryExtractionClient inner, EvalMeter meter, EvalCursor cursor,
    List<(int Msg, string Content)> proposals, string model) : IMemoryExtractionClient
{
    public async Task<MemoryExtractionOutput> ExtractAsync(MemoryExtractionInput input, CancellationToken ct)
    {
        var sent = string.Join("\n", new[] { input.Target }
            .Concat(input.Recent.Select(m => m.Content))
            .Concat(input.ExistingMemories.Select(m => m.Record.Content))
            .Concat(input.ExistingRelations.Select(r => r.SubjectName + " " + r.Relation.Predicate + " " + r.ObjectName))
            .Concat(input.ExistingPredicates));
        meter.Guard(model, EvalMeter.Tokens(sent), 2000);
        var output = await inner.ExtractAsync(input, ct);
        foreach (var candidate in output.Candidates) proposals.Add((cursor.Msg, candidate.Content));
        var received = JsonSerializer.Serialize(output.Candidates);
        meter.Record("extractor", model, EvalMeter.Tokens(sent), EvalMeter.Tokens(received), sent, received);
        return output;
    }
}

public sealed class RecordingClaimExtraction(IMemoryClaimExtractionClient inner, EvalMeter meter, EvalCursor cursor,
    List<(int Msg, string Content)> proposals, string model) : IMemoryClaimExtractionClient
{
    public async Task<MemoryClaimExtractionOutput> ExtractAsync(MemoryClaimExtractionInput input, CancellationToken ct)
    {
        var sent = string.Join("\n", new[] { input.Current }
            .Concat(input.Recent.Select(m => m.Content))
            .Concat(input.Claims.Select(m => m.Record.Content))
            .Concat(input.Entities.SelectMany(e => e.Facts)));
        meter.Guard(model, EvalMeter.Tokens(sent), 2000);
        var output = await inner.ExtractAsync(input, ct);
        foreach (var claim in output.Claims) proposals.Add((cursor.Msg, claim.Text));
        var received = JsonSerializer.Serialize(output.Claims);
        meter.Record("extractor", model, EvalMeter.Tokens(sent), EvalMeter.Tokens(received), sent, received);
        return output;
    }
}

public sealed class MeteredEmbedding(IMemoryEmbeddingClient inner, EvalMeter meter, string model) : IMemoryEmbeddingClient
{
    public async Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        meter.Guard(model, EvalMeter.Tokens(text), 0);
        var vector = await inner.EmbedAsync(text, ct);
        meter.Record("embeddings", model, EvalMeter.Tokens(text), 0, text, $"vetor[{vector.Length}]");
        return vector;
    }
}
