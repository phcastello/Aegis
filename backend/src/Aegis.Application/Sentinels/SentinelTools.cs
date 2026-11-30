using System.Text.Json;
using System.Text.Json.Serialization;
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
    public override string Description => "Cria um acompanhamento específico após pedido explícito do usuário ou aceitação de um acompanhamento. Preserve o assunto, o que ele quer descobrir e quando vale avisar em objective. Para o acompanhamento geral da caixa, use sentinel_enable_general_gmail. Use sources [gmail] quando ele pedir acompanhamento de e-mails ou delegar a fonte. Omita intervalMinutes quando ele não escolher um intervalo. Quando ele limitar a duração, como até sexta, passe o horário de encerramento em endsAt no formato ISO 8601 com fuso. Uma busca pontual no Gmail usa email_search. Só um pedido do usuário autoriza criar um acompanhamento.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"objective":{"type":"string","minLength":1},"sources":{"type":"array","minItems":1,"uniqueItems":true,"items":{"type":"string","enum":["gmail"]}},"intervalMinutes":{"type":"integer","minimum":1,"maximum":1440},"endsAt":{"type":"string","format":"date-time","description":"Data e hora de encerramento em ISO 8601, com fuso explícito."}},"required":["objective"],"additionalProperties":false}
        """);

    private sealed record Arguments(string Objective, string[]? Sources = null, int? IntervalMinutes = null,
        JsonElement? EndsAt = null);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        var sentinel = await Service.CreateAsync(context.ConversationId, request.Objective,
            request.Sources ?? ["gmail"], request.IntervalMinutes, ct, ReadEndsAt(request.EndsAt));
        References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinel });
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

public sealed class SentinelListTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_list";
    public override string Description => "Lista o acompanhamento geral do Gmail (isGeneral) e os acompanhamentos específicos, com situação, fontes, próxima checagem e encerramento previsto quando definido. Consulte antes de alterar ou revisar um sentinel cujo identificador ainda não foi observado nesta conversa. Esclareça com o usuário se houver mais de um alvo plausível.";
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
    public override string Description => "Atualiza um acompanhamento após pedido explícito do usuário. Use um sentinelId observado nesta conversa. Omita os campos que devem ser preservados. Use state paused ou active para pausar ou retomar. Use deleted para excluir um acompanhamento específico. Em acompanhamentos específicos, passe endsAt no formato ISO 8601 com fuso para alterar a data de encerramento. Pergunte qual é o alvo se houver ambiguidade. Só o usuário autoriza alterações.";
    public override JsonElement ParametersSchema { get; } = Schema("""
        {"type":"object","properties":{"sentinelId":{"type":"string"},"objective":{"type":"string","minLength":1},"sources":{"type":"array","minItems":1,"uniqueItems":true,"items":{"type":"string","enum":["gmail"]}},"intervalMinutes":{"type":"integer","minimum":1,"maximum":1440},"state":{"type":"string","enum":["active","paused","deleted"]},"endsAt":{"type":"string","format":"date-time","description":"Nova data e hora de encerramento em ISO 8601, com fuso explícito."}},"required":["sentinelId"],"additionalProperties":false}
        """);

    private sealed record Arguments(Guid SentinelId, string? Objective = null, string[]? Sources = null,
        int? IntervalMinutes = null, string? State = null, JsonElement? EndsAt = null);

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        RequireUserTurn(context);
        var request = arguments.Deserialize<Arguments>(JsonOptions)!;
        References.Require(context.ConversationId, request.SentinelId);
        if (request is { Objective: null, Sources: null, IntervalMinutes: null, State: null, EndsAt: null })
            throw new ArgumentException("Informe a alteração solicitada.");

        var sentinel = await Service.UpdateAsync(request.SentinelId, request.Objective,
            request.Sources, request.IntervalMinutes, request.State, ct, ReadEndsAt(request.EndsAt));
        References.Remember(context.ConversationId, sentinel.Id);
        return Ok(new { sentinel });
    }
}

public sealed class SentinelHistoryTool(ISentinelService service, SentinelToolReferences references) : SentinelTool(service, references)
{
    public override string Name => "sentinel_history";
    public override string Description => "Consulta as decisões de um sentinel observado nesta conversa. Use para explicar por que a Aegis avisou, adiou ou descartou uma observação. Cada entrada tem um ID de decisão que pode ser usado em sentinel_acknowledge se o usuário reconhecer um aviso específico. Preserve a referência da fonte quando ela estiver disponível.";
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
        return Ok(new { request.SentinelId, history });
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
