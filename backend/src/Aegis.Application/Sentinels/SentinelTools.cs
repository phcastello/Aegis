// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Application.Memory;
using Aegis.Application.Tools;

namespace Aegis.Application.Sentinels;

/// <summary>Scopes model-facing references to recent observations in the same conversation.</summary>
public sealed class SentinelToolReferences(TimeProvider clock)
{
    private const int Capacity = 4096;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private readonly object gate = new();
    private readonly Dictionary<(Guid ConversationId, Guid SentinelId, Guid? DecisionId), DateTimeOffset> references = [];

    internal void Remember(Guid conversationId, Guid sentinelId, Guid? decisionId = null)
    {
        if (conversationId == Guid.Empty || sentinelId == Guid.Empty || decisionId == Guid.Empty)
            return;

        lock (gate)
        {
            var key = (conversationId, sentinelId, decisionId);
            if (references.Count == Capacity && !references.ContainsKey(key))
                references.Remove(references.MinBy(pair => pair.Value).Key);
            references[key] = clock.GetUtcNow().Add(Lifetime);
        }
    }

    internal void Require(Guid conversationId, Guid sentinelId, Guid? decisionId = null)
    {
        lock (gate)
        {
            if (references.TryGetValue((conversationId, sentinelId, decisionId), out var expires) && expires > clock.GetUtcNow())
                return;
        }

        throw new SentinelException("sentinel_reference_required", decisionId.HasValue
            ? "Consulte sentinel_history nesta conversa e use o ID da decisão real."
            : "Consulte sentinel_list nesta conversa e use o ID do sentinel real.");
    }
}

public abstract class SentinelTool(ISentinelService service, SentinelToolReferences references) : IAegisTool
{
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    protected ISentinelService Service => service;
    protected SentinelToolReferences References => references;

    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement ParametersSchema { get; }

    protected static JsonElement Schema(string json) => JsonSerializer.Deserialize<JsonElement>(json);
    protected static AegisToolResult Ok(object data) => new(true, JsonSerializer.Serialize(data, JsonOptions));

    public async Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            ValidateShape(arguments);
            return await RunAsync(arguments, context, cancellationToken);
        }
        catch (SentinelException error)
        {
            return Failure(error.Code, error.Message);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or FormatException or InvalidOperationException)
        {
            return Failure("invalid_tool_arguments", "Parâmetros inválidos. Use os campos do schema e referências retornadas nesta conversa.");
        }
    }

    protected static void RequireUserTurn(ToolExecutionContext context)
    {
        if (context.ConversationId == Guid.Empty || context.UserMessageId == Guid.Empty || string.IsNullOrWhiteSpace(context.UserContent))
            throw new SentinelException("sentinel_user_intent_required", "A alteração exige um pedido ou uma aceitação explícita do usuário.");
    }

    protected static DateTimeOffset? ReadEndsAt(JsonElement? value)
    {
        if (value is not { } date) return null;

        var text = date.ValueKind == JsonValueKind.String ? date.GetString() : null;
        if (text is null || !text.Contains('T') ||
            !(text.EndsWith('Z') || text.Length >= 6 && (text[^6] is '+' or '-') && text[^3] == ':') ||
            !date.TryGetDateTimeOffset(out var endsAt))
            throw new SentinelException("sentinel_invalid_ends_at", "Informe uma data e hora ISO 8601 com fuso para encerrar o acompanhamento.");

        return endsAt.ToUniversalTime();
    }

    protected abstract Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct);

    // Notes for the model to pass on to the owner. They never refuse the change.
    protected async Task<string[]> WarningsAsync(SentinelView sentinel, CancellationToken ct)
    {
        var warnings = new List<string>();
        if (sentinel.State == "active" && sentinel.Sources.Contains(SentinelTasks.SourceKind))
        {
            var active = (await Service.ListAsync(ct)).Count(s => s.State == "active" && s.Sources.Contains(SentinelTasks.SourceKind));
            if (active > SentinelTasks.ActiveCountWarning)
                warnings.Add($"Há {active} tarefas programadas ativas, mais de {SentinelTasks.ActiveCountWarning}. Avise o usuário em uma frase e diga que ele pode pausar as que não usa.");
            // Only a task that runs at this interval deserves the note; a paused or ended one does not.
            if (sentinel.IntervalMinutes < SentinelTasks.QuietIntervalMinutes)
                warnings.Add($"A tarefa roda a cada {sentinel.IntervalMinutes} minutos. Avise o usuário em uma frase que intervalos curtos gastam mais e geram mais avisos, e pergunte se quer manter.");
        }
        // 1440 minutes in a day: an interval under 288 asks for more looks than the day's limit allows.
        if (sentinel.State == "active" && sentinel.Sources.Contains("initiative") && 1440 / sentinel.IntervalMinutes > SentinelTasks.InitiativeMaximumLooks)
            warnings.Add($"A iniciativa olha no máximo {SentinelTasks.InitiativeMaximumLooks} vezes por dia, pelo limite de olhadas e de gasto do dia. Diga ao usuário em uma frase que ela vai olhar até {SentinelTasks.InitiativeMaximumLooks} vezes por dia, não tantas quanto ele pediu.");
        return warnings.ToArray();
    }

    private void ValidateShape(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("O objeto de argumentos é obrigatório.");

        var allowed = ParametersSchema.GetProperty("properties");
        var provided = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (!provided.Add(property.Name) || !allowed.TryGetProperty(property.Name, out _) || property.Value.ValueKind == JsonValueKind.Null)
                throw new ArgumentException("Campo desconhecido, repetido ou nulo.");
        }

        if (ParametersSchema.TryGetProperty("required", out var required) && required.EnumerateArray().Any(field => !provided.Contains(field.GetString()!)))
            throw new ArgumentException("Falta um argumento obrigatório.");
    }

    private static AegisToolResult Failure(string code, string message) =>
        new(false, JsonSerializer.Serialize(new { error = code, message }, JsonOptions), code);
}

public sealed class SentinelCreateTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_create";
    public override string Description => "Cria um acompanhamento específico após pedido explícito ou aceitação do usuário. Para tarefas programadas (monitorar um assunto público na internet), use sources [task] e descreva em objective o que pesquisar e quando avisar; intervalMinutes vai de 1 minuto a 31 dias (padrão 1440, uma vez por dia); maxNoticesPerDay é opcional e só se o usuário pedir um limite; sem ele não há limite diário. Se a resposta trouxer warnings, avise o usuário na conversa com o aviso dado. Para avisos importantes do GitHub, use sources [github]; o token precisa estar configurado no servidor. Para alertas vermelhos do INMET, avisados só quando você está na área e fora de casa, use sources [weather_alert]; o intervalo padrão é 180 minutos. Para mudanças no Google Agenda feitas por outras pessoas nas próximas 48 horas, use sources [google_calendar]; o intervalo padrão é 15 minutos. Preserve o assunto, o que ele quer descobrir e quando vale avisar em objective. Para o acompanhamento geral da caixa, use sentinel_enable_general_gmail. Para receber notícias de tecnologia continuamente, use sentinel_enable_technology_news. Use sources [gmail] quando ele pedir acompanhamento de e-mails ou delegar a fonte. Omita intervalMinutes quando ele não escolher um intervalo. Quando ele limitar a duração, como até sexta, passe o horário de encerramento em endsAt no formato ISO 8601 com fuso. Para a iniciativa da Aegis (ela pensa sobre a vida dele e pesquisa por conta própria, em horas variadas, ao menos uma vez por dia), use sources [initiative] sem objective; só depois de pedido ou aceitação explícita, e há uma só. Uma busca pontual no Gmail usa email_search.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"objective":{"type":"string","minLength":1},"sources":{"type":"array","minItems":1,"uniqueItems":true,"items":{"type":"string","enum":["gmail","weather_alert","google_calendar","github","task","initiative"]}},"intervalMinutes":{"type":"integer","minimum":1,"maximum":44640,"description":"Em e-mails, alertas e GitHub, até 1440. Em tarefas, até 44640 (31 dias)."},"maxNoticesPerDay":{"type":"integer","minimum":1,"maximum":1000,"description":"Limite diário de avisos de uma tarefa. Só se o usuário pedir; omitir significa sem limite."},"endsAt":{"type":"string","format":"date-time","description":"Data e hora de encerramento em ISO 8601, com fuso explícito."}},"additionalProperties":false}
        """);

    private sealed record Arguments(string? Objective = null, string[]? Sources = null, int? IntervalMinutes = null,
        JsonElement? EndsAt = null, int? MaxNoticesPerDay = null);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        var sentinel = await Service.CreateAsync(context.ConversationId, request.Objective ?? "",
            request.Sources ?? ["gmail"], request.IntervalMinutes, ct, ReadEndsAt(request.EndsAt), request.MaxNoticesPerDay);
        References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinel, warnings = await WarningsAsync(sentinel, ct) });
    }
}

public sealed class SentinelEnableGeneralGmailTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_enable_general_gmail";
    public override string Description => "Ativa ou retoma o acompanhamento geral da caixa Gmail já conectada. Use após um pedido ou aceitação explícitos do usuário para acompanhar o Gmail todo e avisar sobre mudanças relevantes com base no contexto conhecido. Há um único acompanhamento geral. Para seguir um assunto específico, use sentinel_create. Consultas de estado e histórico usam sentinel_list e sentinel_history. Só o usuário autoriza ativar.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{},"additionalProperties":false}""");

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var sentinel = await Service.EnableGeneralGmailAsync(ct);
        References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinel });
    }
}

public sealed class SentinelEnableTechnologyNewsTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_enable_technology_news";
    public override string Description => "Ativa ou retoma o acompanhamento geral de notícias de tecnologia a pedido explícito do usuário. O mesmo acompanhamento seleciona poucas notícias de acordo com os interesses, verifica fontes independentes e publica um resumo bom de ouvir com links na conversa Aegis. Em interests envie o perfil completo de interesses em linguagem natural quando o usuário pedir para escolhê-lo ou mudá-lo. Omita para manter o perfil existente ou usar os interesses padrão. Use exemplos de notícias anteriores para entender os temas preferidos. Uma consulta pontual de notícias usa pesquisa web. Para consultar ou pausar o acompanhamento, use sentinel_list e sentinel_update.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"interests":{"type":"string","minLength":1,"maxLength":1000,"description":"Perfil de interesses em linguagem natural. Exemplo: dou prioridade a chips de inferência, modelos implementados em silício e aquisições que mudem a tecnologia. Omitir conserva a preferência atual."}},"additionalProperties":false}
        """);

    private sealed record Arguments(string? Interests = null);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var interests = arguments.Deserialize<Arguments>(JsonOptions)!.Interests?.Trim();
        if (interests is { Length: 0 or > 1000 })
            throw new SentinelException("sentinel_invalid_interests", "Descreva os temas que mais te interessam em até mil caracteres.");
        var sentinel = await Service.EnableTechnologyNewsAsync(interests, ct);
        References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinel });
    }
}

public sealed class SentinelListTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_list";
    public override string Description => "Lista os acompanhamentos gerais do Gmail e de notícias de tecnologia (isGeneral) e os acompanhamentos específicos de e-mails. Use sources para distinguir gmail, technology_news e github. A lista inclui situação, próxima checagem e encerramento previsto quando definido. Consulte antes de alterar um sentinel cujo identificador ainda não foi observado nesta conversa. Esclareça com o usuário se houver mais de um alvo plausível.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{},"additionalProperties":false}""");

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        var sentinels = await Service.ListAsync(ct);
        foreach (var sentinel in sentinels)
            References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinels });
    }
}

public sealed class SentinelUpdateTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_update";
    public override string Description => "Atualiza um acompanhamento após pedido explícito do usuário. Use um sentinelId observado nesta conversa. Omita os campos que devem ser preservados. Use state paused ou active para pausar ou retomar, inclusive no acompanhamento de notícias. Use deleted para excluir um acompanhamento específico. Para a iniciativa própria, intervalMinutes vai de 240 a 1440 minutos e dá quantas olhadas de rotina ela faz por dia, em horas variadas: 1440 é uma, 720 são duas (de 12 em 12 horas), no máximo cinco. Vale na hora. Para tarefas programadas, intervalMinutes e maxNoticesPerDay podem ser alterados aqui; clearNoticeLimit true remove o limite diário. Se a resposta trouxer warnings, avise o usuário na conversa. Em acompanhamentos específicos, passe endsAt no formato ISO 8601 com fuso para alterar a data de encerramento. Para redefinir os interesses de notícias, use sentinel_enable_technology_news quando o usuário pedir para acompanhar com o novo perfil. Esclareça qual é o alvo se houver ambiguidade.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"sentinelId":{"type":"string"},"objective":{"type":"string","minLength":1},"sources":{"type":"array","minItems":1,"uniqueItems":true,"items":{"type":"string","enum":["gmail","weather_alert","google_calendar","github","task"]}},"intervalMinutes":{"type":"integer","minimum":1,"maximum":44640,"description":"Em e-mails, alertas e GitHub, até 1440. Em tarefas, até 44640 (31 dias)."},"clearNoticeLimit":{"type":"boolean","description":"Use true para remover o limite diário da tarefa."},"maxNoticesPerDay":{"type":"integer","minimum":1,"maximum":1000,"description":"Limite diário de avisos de uma tarefa. Só se o usuário pedir; omitir significa sem limite."},"state":{"type":"string","enum":["active","paused","deleted"]},"endsAt":{"type":"string","format":"date-time","description":"Nova data e hora de encerramento em ISO 8601, com fuso explícito."}},"required":["sentinelId"],"additionalProperties":false}
        """);

    private sealed record Arguments(Guid SentinelId, string? Objective = null, string[]? Sources = null,
        int? IntervalMinutes = null, string? State = null, JsonElement? EndsAt = null, int? MaxNoticesPerDay = null,
        bool ClearNoticeLimit = false);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        References.Require(context.ConversationId, request.SentinelId);
        if (request is { Objective: null, Sources: null, IntervalMinutes: null, State: null, EndsAt: null, MaxNoticesPerDay: null, ClearNoticeLimit: false })
            throw new ArgumentException("Informe a alteração solicitada.");

        var sentinel = await Service.UpdateAsync(request.SentinelId, request.Objective,
            request.Sources, request.IntervalMinutes, request.State, ct, ReadEndsAt(request.EndsAt),
            request.MaxNoticesPerDay, request.ClearNoticeLimit);
        References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinel, warnings = await WarningsAsync(sentinel, ct) });
    }
}

public sealed class SentinelHistoryTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_history";
    public override string Description => "Consulta as decisões de um sentinel observado nesta conversa. Use para explicar por que a Aegis avisou, adiou ou descartou uma observação. Cada entrada tem um ID de decisão que pode ser usado em sentinel_acknowledge se o usuário reconhecer um aviso específico. Preserve a referência da fonte quando ela estiver disponível. Para a iniciativa própria, a resposta também traz initiative: os assuntos investigados mais recentes, o limite para a próxima olhada (não é uma hora marcada: ela olha quando há motivo), quanto da memória já foi vista, as olhadas recentes com o motivo de cada uma e a falha atual, se houver. Diga algo como: olho de novo quando houver novidade ou, no mais tardar, até esse horário. Use isso quando o usuário perguntar o que a Aegis andou investigando.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"sentinelId":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":100}},"required":["sentinelId"],"additionalProperties":false}
        """);

    private sealed record Arguments(Guid SentinelId, int Limit = 20);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        References.Require(context.ConversationId, request.SentinelId);
        var history = await Service.HistoryAsync(request.SentinelId, request.Limit, ct);
        foreach (var decision in history)
            References.Remember(context.ConversationId, request.SentinelId, decision.Id);
        return Ok(new { request.SentinelId, history, initiative = await Service.InitiativeStatusAsync(request.SentinelId, ct) });
    }
}

public sealed class SentinelAcknowledgeTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_acknowledge";
    public override string Description => "Reconhece um aviso específico quando o usuário deixou explícito que tomou ciência dele. Use o sentinelId e o decisionId observados nesta conversa por sentinel_history. Reconhecer o aviso é diferente de concluir a tarefa e abrir a conversa não constitui reconhecimento.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"sentinelId":{"type":"string"},"decisionId":{"type":"string"}},"required":["sentinelId","decisionId"],"additionalProperties":false}
        """);

    private sealed record Arguments(Guid SentinelId, Guid DecisionId);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        References.Require(context.ConversationId, request.SentinelId, request.DecisionId);
        var acknowledgement = await Service.AcknowledgeAsync(request.SentinelId, request.DecisionId, ct);
        return Ok(new { acknowledgement });
    }
}

public sealed class NoticeLessonSaveTool(ISentinelService service, SentinelToolReferences references, INoticeLessons lessons) : SentinelTool(service, references)
{
    private static readonly string[] SourceKinds = ["gmail", "weather_alert", "google_calendar", "github", "technology_news", "task", "initiative"];

    public override string Name => "notice_lesson_save";
    public override string Description => "Guarda uma lição sobre avisos quando o proprietário diz o que vale ou não vale a pena avisar, ou elogia ou rejeita um tipo de aviso, inclusive ao responder um aviso. Use esta ferramenta, e não memory_remember, para isso. Escreva o texto nas palavras dele, em até 500 caracteres. Omita sourceKind para valer para todas as fontes. Se a mesma mensagem também trouxer outro fato duradouro sobre a vida dele, passe hasOtherLastingFact true; sem isso, a mensagem não entra na memória comum. Não precisa de confirmação: a lição pode ser removida com notice_lesson_remove.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"text":{"type":"string","minLength":1,"maxLength":500},"sourceKind":{"type":"string","enum":["gmail","weather_alert","google_calendar","github","technology_news","task","initiative"]},"hasOtherLastingFact":{"type":"boolean"}},"required":["text","hasOtherLastingFact"],"additionalProperties":false}
        """);

    private sealed record Arguments(string Text, string? SourceKind = null, bool HasOtherLastingFact = true);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 500)
            throw new ArgumentException("A lição precisa ter de 1 a 500 caracteres.");
        if (request.SourceKind is not null && !SourceKinds.Contains(request.SourceKind))
            throw new ArgumentException("Fonte desconhecida.");
        try { MemorySecretGuard.RejectIfSecret(request.Text); }
        catch (MemoryException error) { throw new SentinelException(error.Code, error.Message); }

        var messageId = context.UserMessageId == Guid.Empty ? (Guid?)null : context.UserMessageId;
        var conversationId = context.ConversationId == Guid.Empty ? (Guid?)null : context.ConversationId;
        var lesson = await lessons.SaveAsync(request.Text, request.SourceKind, messageId, conversationId, !request.HasOtherLastingFact, ct);
        return Ok(new { lesson });
    }
}

public sealed class NoticeLessonListTool(ISentinelService service, SentinelToolReferences references, INoticeLessons lessons) : SentinelTool(service, references)
{
    public override string Name => "notice_lesson_list";
    public override string Description => "Lista as lições sobre avisos que o proprietário ensinou. Use quando ele perguntar o que já ficou combinado sobre avisos, ou antes de remover uma. Passe sourceKind para ver as lições daquela fonte e as que valem para todas.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"sourceKind":{"type":"string","enum":["gmail","weather_alert","google_calendar","github","technology_news","task","initiative"]}},"additionalProperties":false}
        """);

    private sealed record Arguments(string? SourceKind = null);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        return Ok(new { lessons = await lessons.ReadAsync(request.SourceKind, ct) });
    }
}

public sealed class NoticeLessonRemoveTool(ISentinelService service, SentinelToolReferences references, INoticeLessons lessons) : SentinelTool(service, references)
{
    public override string Name => "notice_lesson_remove";
    public override string Description => "Remove uma lição sobre avisos pelo id retornado por notice_lesson_list, quando o proprietário pedir para esquecer ou mudar essa regra de aviso. Não precisa de confirmação.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"lessonId":{"type":"string","format":"uuid"}},"required":["lessonId"],"additionalProperties":false}
        """);

    private sealed record Arguments(Guid LessonId);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        if (!await lessons.RemoveAsync(request.LessonId, ct))
            throw new SentinelException("notice_lesson_not_found", "Lição não encontrada.");
        return Ok(new { removed = true, lessonId = request.LessonId });
    }
}
