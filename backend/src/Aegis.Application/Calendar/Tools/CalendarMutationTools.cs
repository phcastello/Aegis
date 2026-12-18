// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Common;
using Aegis.Application.Email;
using Aegis.Application.Tools;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aegis.Application.Calendar.Tools;

public abstract class CalendarMutationTool(IAegisDbContext db, ICalendarService calendar,
    CalendarToolContextService toolContext, ILogger? logger) : CalendarToolBase
{
    private const int BatchLimit = 10;
    protected abstract string ActionType { get; }
    protected abstract JsonElement ItemSchema { get; }

    protected static JsonElement BatchSchema(JsonElement itemSchema)
    {
        var single = itemSchema.GetRawText();
        var batch = JsonNode.Parse(single)!.AsObject();
        batch.Remove("required");
        batch["properties"]!["events"] = new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = BatchLimit,
            ["description"] = "Até dez eventos distintos observados. Use apenas events no objeto principal. Cada item identifica seu calendário e usa os mesmos campos do formato singular.",
            ["items"] = JsonNode.Parse(single)
        };
        batch["oneOf"] = new JsonArray(
            new JsonObject { ["required"] = new JsonArray("events") },
            new JsonObject { ["required"] = new JsonArray("eventId") });
        return JsonSerializer.SerializeToElement(batch);
    }

    protected override async Task<AegisToolResult> RunAsync(JsonElement arguments, ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (!await PendingActionGuard.HasValidUserMessageAsync(db, context, cancellationToken: cancellationToken))
            return Error("invalid_calendar_tool_arguments", "A mensagem atual precisa pertencer a esta conversa.");

        var isBatch = arguments.TryGetProperty("events", out var events);
        if (isBatch && (arguments.EnumerateObject().Count() != 1 || events.ValueKind != JsonValueKind.Array ||
            events.GetArrayLength() is < 1 or > BatchLimit))
            return Error("invalid_calendar_tool_arguments", "Use somente events, com um a dez eventos, ou os campos de um único evento.");

        var items = isBatch ? events.EnumerateArray().Select(ReadItem).ToArray() : [ReadItem(arguments)];
        var eventIds = items.Select(item => item.EventId).Distinct().ToArray();
        var previous = db.PendingCalendarActions.Where(action => action.ConversationId == context.ConversationId &&
            eventIds.Contains(action.EventId) && action.SupersededAt == null &&
            (action.CancelledAt == null || action.MayHaveAppliedChanges))
            .OrderByDescending(action => action.CreatedAt).ToList();

        // Reject stale, ambiguous, or duplicate references for the whole batch before any write.
        var targets = new HashSet<(string CalendarId, string EventId)>();
        var resolved = new List<ResolvedItem>(items.Length);
        foreach (var item in items)
        {
            var calendarId = await ResolveCalendarAsync(item, previous, context, cancellationToken);
            if (!targets.Add((calendarId, item.EventId)))
                return Error("invalid_calendar_tool_arguments", "O lote repete um evento da mesma agenda. Informe uma ação por evento.");
            var prior = previous.Where(action => action.CalendarId == calendarId && action.EventId == item.EventId).ToArray();
            resolved.Add(new(calendarId, item, prior));
        }

        if (!isBatch)
            return await ExecuteItemAsync(resolved[0], context, cancellationToken);

        var results = new List<object>(resolved.Count);
        var succeeded = 0;
        var unknown = 0;
        foreach (var target in resolved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await ExecuteItemAsync(target, context, cancellationToken);
            var body = JsonSerializer.Deserialize<JsonElement>(result.Content);
            if (result.Success) succeeded++;
            else if (result.ErrorCode == "calendar_action_outcome_unknown" ||
                body.TryGetProperty("status", out var status) && status.GetString() == "unknown") unknown++;
            results.Add(new { index = results.Count + 1, target.CalendarId, target.Item.EventId, result.Success, result.ErrorCode, result = body });
        }
        var complete = succeeded == results.Count;
        var batchStatus = complete ? "completed" : succeeded > 0 ? "partial" : unknown > 0 ? "unknown" : "failed";
        return new(complete, JsonSerializer.Serialize(new { status = batchStatus, verified = complete, succeeded,
            failed = results.Count - succeeded - unknown, unknown, results,
            userMessage = complete ? "Todos os eventos foram processados e verificados no Google."
                : "Informe os eventos concluídos, as falhas e os resultados incertos. Verifique os incertos antes de repetir." },
            JsonOptions), complete ? null : "calendar_batch_" + batchStatus);
    }

    private MutationItem ReadItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new CalendarException("invalid_calendar_tool_arguments", "Cada evento deve ser um objeto com o ID observado e seus próprios campos.");
        var allowed = ItemSchema.GetProperty("properties");
        var fields = new Dictionary<string, JsonElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
        {
            if (!allowed.TryGetProperty(property.Name, out _) || !seen.Add(property.Name) ||
                property.Name == "description" && property.Value.ValueKind != JsonValueKind.String)
                throw new CalendarException("invalid_calendar_tool_arguments", "Cada evento deve usar os campos do schema uma única vez; description deve ser texto.");
            if (property.Name is not "calendarId" and not "eventId") fields.Add(property.Name, property.Value);
        }
        var changes = JsonSerializer.SerializeToElement(fields).Deserialize<CalendarEventChanges>(JsonOptions)!;
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(changes, JsonOptions)));
        return new(RequiredId(item), OptionalCalendarId(item), changes, fingerprint);
    }

    private async Task<string> ResolveCalendarAsync(MutationItem item, IReadOnlyList<PendingCalendarAction> previous,
        ToolExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            return (await toolContext.ResolveEventAsync(context.ConversationId, item.EventId, item.CalendarId, cancellationToken)).CalendarId;
        }
        catch (CalendarException e) when (e.Code == "invalid_calendar_tool_arguments" && item.CalendarId is not null &&
            previous.Any(action => action.CalendarId == item.CalendarId && action.EventId == item.EventId &&
                MatchesRequest(action, item.Fingerprint, context.UserMessageId)))
        {
            // Recovery still has an exact, previously authorized target even if
            // it vanished from search results after an uncertain deletion.
            return item.CalendarId;
        }
    }

    private bool MatchesRequest(PendingCalendarAction action, string fingerprint, Guid userMessageId) =>
        action.ActionType == ActionType && CalendarCreateEventTool.Payload(action).MutationRequest is { } request &&
        request.Fingerprint == fingerprint &&
        (request.UserMessageId == userMessageId || action.ExecutedAt is null && action.MayHaveAppliedChanges);

    private async Task<AegisToolResult> ExecuteItemAsync(ResolvedItem target, ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            var item = target.Item;
            var attempt = target.Previous.FirstOrDefault(action => MatchesRequest(action, item.Fingerprint, context.UserMessageId));
            if (target.Previous.Any(action => action != attempt && action.ExecutedAt is null && action.MayHaveAppliedChanges))
                return Error("calendar_action_outcome_unknown", "Uma tentativa anterior pode ter alterado este evento. Consulte o estado antes de aplicar outra mudança.");
            if (attempt is null)
            {
                var payload = await calendar.PrepareAsync(ActionType, target.CalendarId, item.EventId, item.Changes, cancellationToken);
                payload = payload with { MutationRequest = new(context.UserMessageId, item.Fingerprint) };
                attempt = new(context.ConversationId, ActionType, item.EventId, JsonSerializer.Serialize(payload, JsonOptions),
                    payload.HumanSummary, DateTimeOffset.UtcNow.AddMinutes(10), target.CalendarId);
                foreach (var proposal in target.Previous.Where(action => action.IsOpen() && CalendarConfirmPendingActionTool.IsLegacyProposal(action)))
                {
                    proposal.Supersede(attempt.Id);
                    db.AddCalendarActionAudit(new(proposal.Id, context.ConversationId, "supersede_" + proposal.ActionType,
                        proposal.EventId, context.UserMessageId, true, "Substituída por um pedido explícito.", proposal.CalendarId));
                }
                db.AddPendingCalendarAction(attempt);
                await db.SaveChangesAsync(cancellationToken);
            }

            return await CalendarConfirmPendingActionTool.ExecutePreparedAsync(db, calendar, toolContext, attempt, context,
                logger ?? NullLogger.Instance, Name, cancellationToken);
        }
        catch (CalendarException e) { return Error(e.Code, e.Message); }
        catch (EmailConnectionException) { return Error("calendar_authorization_failed", "Verifique a autorização da conta Google."); }
        catch (HttpRequestException) { return Error("calendar_temporarily_unavailable", "Google está temporariamente indisponível."); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return Error("calendar_temporarily_unavailable", "Google demorou a responder."); }
    }

    private sealed record MutationItem(string EventId, string? CalendarId, CalendarEventChanges Changes, string Fingerprint);
    private sealed record ResolvedItem(string CalendarId, MutationItem Item, IReadOnlyList<PendingCalendarAction> Previous);
}

public sealed class CalendarUpdateEventTool(IAegisDbContext db, ICalendarService calendar, CalendarToolContextService toolContext,
    ILogger<CalendarUpdateEventTool>? logger = null) : CalendarMutationTool(db, calendar, toolContext, logger)
{
    private static readonly JsonElement SingleItem = CalendarPrepareActionTool.MutationSchema(false);
    public override string Name => "calendar_update_event";
    protected override string ActionType => CalendarActionTypes.Update;
    protected override JsonElement ItemSchema => SingleItem;
    public override JsonElement ParametersSchema { get; } = BatchSchema(SingleItem);
    public override string Description => "Altera e verifica agora eventos observados no Google Calendar após pedido explícito do usuário. Para até dez eventos, use events com calendarId, eventId e os campos pedidos de cada evento. Resolva o calendário de origem e a ocorrência correta antes de agir; esclareça apenas alvos ou mudanças ambíguos. Preserve campos omitidos e a duração ao mover horários. Para acrescentar à anotação, leia o texto completo antes. Para acrescentar alertas, preserve os existentes, use reminderMode e envie a lista completa. Alertas de antecedência de um compromisso são alterações do evento. Atua sobre ocorrências observadas. Para revisar uma proposta legada ainda pendente, use calendar_amend_pending_action. Informe resultados por evento; só afirme sucesso quando verificado e verifique efeitos incertos antes de repetir.";
}

public sealed class CalendarDeleteEventTool(IAegisDbContext db, ICalendarService calendar, CalendarToolContextService toolContext,
    ILogger<CalendarDeleteEventTool>? logger = null) : CalendarMutationTool(db, calendar, toolContext, logger)
{
    public override string Name => "calendar_delete_event";
    protected override string ActionType => CalendarActionTypes.Delete;
    protected override JsonElement ItemSchema => EventReferenceSchema;
    public override JsonElement ParametersSchema { get; } = BatchSchema(EventReferenceSchema);
    public override string Description => "Exclui e verifica agora eventos observados no Google Calendar após pedido explícito do usuário. Para até dez eventos, use events com calendarId e eventId de cada evento. Confira a agenda de origem, a ocorrência e o intervalo solicitados; esclareça seleções ambíguas. Informe resultados por evento e verifique efeitos incertos antes de repetir.";
}
