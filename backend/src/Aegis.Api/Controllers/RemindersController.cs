// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Security.Claims;
using System.Text.Json;
using Aegis.Api.Nodes;
using Aegis.Api.Nodes.Transport;
using Aegis.Application.Reminders;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
namespace Aegis.Api.Controllers;

[ApiController, Route("api/nodes/reminders"), Authorize(Policy = "NodeManagement"), ServiceFilter(typeof(NodeApiFilter)), RequestSizeLimit(8192)]
public sealed class RemindersController(AegisDbContext db, ReminderStore store, ReminderActionService actions, TimeProvider clock, IReminderSeriesStore seriesStore) : ControllerBase
{
    public sealed record CreateRequest(string Text, string? DueAt, string TimeZoneId = "America/Sao_Paulo", string DeliveryPolicy = "allEligible", bool Urgent = false, string[]? Items = null);
    public sealed record UpdateRequest(int ExpectedRevision, string? Text = null, string? DueAt = null, string? TimeZoneId = null, bool? Urgent = null, string[]? Items = null);
    public sealed record SpokenReport(string Reason, Guid? MessageId = null);
    [HttpGet] public async Task<IActionResult> List(CancellationToken ct, [FromQuery] int offset = 0, [FromQuery] int seriesOffset = 0, [FromQuery] Guid? focusId = null, [FromQuery] int v = 1)
    {
        if (offset is < 0 or > 1_000_000 || seriesOffset is < 0 or > 1_000_000 || focusId == Guid.Empty) return BadRequest(new { code = "invalid_page", error = "Página ou referência inválida." });
        // v=2 lists every row of the task view; without it the list is what older apps know: no untimed and no waiting rows.
        var all = db.Reminders.AsNoTracking().AsQueryable();
        if (v < 2) all = all.Where(r => r.DueAtUtc != Reminder.NoDue);
        var rows = await (v >= 2
            // Rang, seen, not delivered, waiting, untimed; then scheduled by time; then the history.
            ? all.OrderBy(r => r.DoneAt == null && r.ExpiredAt == null && r.Status != ReminderStatus.Cancelled && (r.AcknowledgedAt == null || r.SeenAt != null)
                    ? (r.DueAtUtc == Reminder.NoDue ? (r.WaitRuleId != null ? 3 : 4) : r.Status == ReminderStatus.Failed ? 2 : r.AcknowledgedAt != null ? 1 : r.TriggeredAt != null ? 0 : 5) : 6)
                .ThenBy(r => r.DoneAt == null && r.ExpiredAt == null && r.Status != ReminderStatus.Cancelled && r.AcknowledgedAt == null && r.TriggeredAt == null && r.DueAtUtc != Reminder.NoDue && r.Status != ReminderStatus.Failed ? (DateTimeOffset?)r.DueAtUtc : null)
            : all.OrderBy(r => r.AcknowledgedAt == null && (r.Status == ReminderStatus.Scheduled || r.Status == ReminderStatus.Processing) ? 0 : 1)
                .ThenBy(r => r.AcknowledgedAt == null && (r.Status == ReminderStatus.Scheduled || r.Status == ReminderStatus.Processing) ? (DateTimeOffset?)r.DueAtUtc : null))
            .ThenByDescending(r => r.DueAtUtc).ThenBy(r => r.Id).Skip(offset).Take(201).ToArrayAsync(ct);
        var hasMore = rows.Length > 200; var reminders = rows.Take(200).ToArray(); var seriesPage = await seriesStore.PageAsync(seriesOffset, ct);
        var focused = focusId is { } id && !reminders.Any(r => r.Id == id) ? await db.Reminders.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) : null;
        var includedIds = reminders.Select(r => r.Id).Concat(focused is null ? [] : new[] { focused.Id }).ToArray();
        var deliveries = await db.Set<ReminderRecipient>().AsNoTracking().Where(r => includedIds.Contains(r.ReminderId)).OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).Take(501)
            .Select(r => new { r.ReminderId, r.Generation, r.NodeId, r.Status, r.ProviderAcceptedAt, r.PostedAt, r.WithdrawnAt }).ToArrayAsync(ct);
        return Ok(new {
            reminders = reminders.Select(ReminderService.View),
            series = seriesPage.Series.Select(s => ReminderSeriesService.View(s, seriesPage.NextDueAt.TryGetValue(s.Id, out var due) ? due : null)),
            deliveries = deliveries.Take(500), hasMoreDeliveries = deliveries.Length > 500,
            hasMore, nextOffset = hasMore ? (int?)(offset + 200) : null,
            seriesHasMore = seriesPage.HasMore, nextSeriesOffset = seriesPage.NextOffset,
            focusedReminder = focused is null ? null : ReminderService.View(focused)
        });
    }
    [HttpPost] public async Task<IActionResult> Create(CreateRequest request, CancellationToken ct)
    {
        try
        {
            if (request.DueAt is not null && !await store.HasNotificationNodeAsync(ct)) return Conflict(new { code = "notifications_unavailable", error = "Habilite um dispositivo para receber lembretes." });
            var zone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
            var reminder = request.DueAt is null ? Reminder.Untimed(request.Text, zone.Id, null, clock.GetUtcNow())
                : new Reminder(request.Text, ReminderService.ParseInstant(request.DueAt), zone.Id, null, clock.GetUtcNow()); reminder.SetDeliveryPolicy(request.DeliveryPolicy); reminder.SetUrgent(request.Urgent, clock.GetUtcNow(), touch: false);
            if (request.Items is { Length: > 0 }) reminder.SetItems(request.Items);
            await store.AddAsync(reminder, ct); return Ok(ReminderService.View(reminder));
        }
        catch (Exception e) when (e is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { return BadRequest(new { code = "invalid_reminder", error = "Confira texto, horário, fuso e política do lembrete." }); }
    }
    [HttpPatch("{id:guid}")] public async Task<IActionResult> Update(Guid id, UpdateRequest request, CancellationToken ct)
    {
        try { return Ok(ReminderService.View(await store.LockedAsync(id, r => {
            if (r.Revision != request.ExpectedRevision) throw new InvalidOperationException("revision_conflict");
            if (request.TimeZoneId is not null) TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
            r.Update(request.Text, request.DueAt is null ? null : ReminderService.ParseInstant(request.DueAt), clock.GetUtcNow(), request.TimeZoneId, request.Urgent, request.Items); return Task.FromResult(r);
        }, ct))); }
        catch (InvalidOperationException) { return Conflict(new { code = "revision_conflict", error = "O lembrete mudou. Atualize a tela." }); }
        catch (ReminderException) { return NotFound(); }
        catch (Exception e) when (e is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { return BadRequest(new { code = "invalid_reminder", error = "Não foi possível alterar esta ocorrência." }); }
    }
    [HttpDelete("{id:guid}")] public async Task<IActionResult> Cancel(Guid id, [FromQuery] int expectedRevision, CancellationToken ct)
    {
        try { return Ok(ReminderService.View(await store.LockedAsync(id, r => { if (r.Revision != expectedRevision) throw new InvalidOperationException("revision_conflict"); r.Cancel(clock.GetUtcNow()); return Task.FromResult(r); }, ct))); }
        catch (ReminderException) { return NotFound(); }
        catch (InvalidOperationException) { return Conflict(new { code = "revision_conflict", error = "O lembrete mudou. Atualize a tela." }); }
        catch (ArgumentException) { return Conflict(new { code = "not_open", error = "Esta tarefa já está fechada." }); }
    }
    public sealed record ShoppingRequest(string Action, string[]? Items = null);
    // The screen and its offline queue: by item text, so repeating a tick later never conflicts.
    [HttpPost("shopping")] public async Task<IActionResult> Shopping(ShoppingRequest request, [FromServices] ReminderService reminders, CancellationToken ct)
    {
        try { var (list, say) = await reminders.ShoppingAsync(null, request.Action, request.Items ?? [], ct); return Ok(new { say, reminder = list is null ? null : ReminderService.View(list) }); }
        catch (ArgumentException e) { return BadRequest(new { code = "invalid_shopping", error = e.Message }); }
    }
    [HttpPost("{id:guid}/actions")] public async Task<IActionResult> Action(Guid id, ReminderActionRequest request, CancellationToken ct)
    {
        try { return Ok(await actions.ApplyAsync(id, request, ct)); }
        catch (ReminderException e) { return BadRequest(new { code = e.Code, error = e.Message }); }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_action" }); }
    }

    [HttpGet("spoken-opportunity")]
    public IActionResult SpokenOpportunity([FromServices] ReminderDeliveryContext context) =>
        context.GetSpokenOpportunity() is { } requiresPrivateAudio ? Ok(new { requiresPrivateAudio }) : NoContent();

    [HttpPost("spoken-claim")]
    public async Task<IActionResult> SpokenClaim([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? request,
        [FromServices] SpokenReminderClaims claims, CancellationToken ct)
    {
        if (request is not { ValueKind: JsonValueKind.Object } body) return NoContent();
        var nodeId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (body.TryGetProperty("useReportedActivity", out var retry))
        {
            if (retry.ValueKind != JsonValueKind.True || body.EnumerateObject().Count() != 1)
                return BadRequest(new { code = "invalid_spoken_claim" });
            var cachedClaim = await claims.ClaimAsync(nodeId, null, ct);
            return cachedClaim is null ? NoContent() : Ok(cachedClaim);
        }

        // Older clients cannot attest to current activity and the audio route.
        if (!body.TryGetProperty("idleMilliseconds", out var idle) ||
            !body.TryGetProperty("privateAudio", out var route) || idle.ValueKind == JsonValueKind.Null)
            return NoContent();
        var hasMedia = body.TryGetProperty("mediaPlaying", out var media);
        var maximum = media.ValueKind == JsonValueKind.True
            ? ReminderDeliveryContext.MaximumMediaIdleMilliseconds : ReminderDeliveryContext.MaximumIdleMilliseconds;
        if (body.EnumerateObject().Count() != (hasMedia ? 3 : 2) || idle.ValueKind != JsonValueKind.Number ||
            !idle.TryGetInt32(out var idleMilliseconds) || idleMilliseconds < 0 || idleMilliseconds > maximum ||
            route.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            (hasMedia && media.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            return BadRequest(new { code = "invalid_spoken_claim" });
        var claim = await claims.ClaimAsync(nodeId, new(idleMilliseconds, route.GetBoolean(), media.ValueKind == JsonValueKind.True), ct);
        return claim is null ? NoContent() : Ok(claim);
    }

    [HttpGet("spoken-status")]
    public IActionResult SpokenStatus([FromServices] ReminderDeliveryContext context) =>
        Ok(new { reason = context.LastReason(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!)) });

    [HttpPost("spoken-report")]
    public async Task<IActionResult> ReportSpoken(SpokenReport request, [FromServices] SpokenReminderClaims claims, CancellationToken ct)
    {
        if (!SpokenReminderClaims.DeviceReasons.Contains(request.Reason)) return BadRequest(new { code = "invalid_spoken_report" });
        await claims.ReportAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), request.Reason, request.MessageId, ct);
        return NoContent();
    }

    [HttpPost("spoken-test")]
    public async Task<IActionResult> SpokenTest([FromServices] SpokenReminderClaims claims, CancellationToken ct)
    {
        var (messageId, reason) = await claims.CreateTestAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), ct);
        return Ok(new { messageId, reason });
    }

    [HttpPost("home-observation")]
    public async Task<IActionResult> ObserveHome(ReminderHomeObservation request, [FromServices] SpokenReminderClaims claims,
        [FromServices] NodeConnectionRegistry connections, CancellationToken ct)
    {
        try
        {
            if (await claims.ObserveHomeAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), request, ct))
                await connections.BroadcastReminderOpportunityAsync(ct);
        }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_home_observation" }); }
        return NoContent();
    }
}

[ApiController, Route("api/nodes/reminder-series"), Authorize(Policy = "NodeManagement"), ServiceFilter(typeof(NodeApiFilter)), RequestSizeLimit(8192)]
public sealed class ReminderSeriesController(ReminderSeriesService series) : ControllerBase
{
    public sealed record CreateRequest(string Text, string TimeZoneId, ReminderRecurrenceRule Rule, string DeliveryPolicy = "allEligible", bool Urgent = false, string[]? Items = null);
    public sealed record ChangeRequest(int ExpectedRevision, string? Text = null, ReminderRecurrenceRule? Rule = null, string? DeliveryPolicy = null, bool? Urgent = null, string[]? Items = null);
    public sealed record RevisionRequest(int ExpectedRevision);
    [HttpGet] public async Task<IActionResult> List(CancellationToken ct, [FromQuery] int offset = 0)
    {
        if (offset is < 0 or > 1_000_000) return BadRequest(new { code = "invalid_page", error = "Página inválida." });
        return Ok(ReminderSeriesService.PageView(await series.PageAsync(null, offset, ct)));
    }
    [HttpPost] public Task<IActionResult> Create(CreateRequest r, CancellationToken ct) => Safely(async () => ReminderSeriesService.View(await series.CreateAsync(null, r.Text, r.TimeZoneId, r.Rule, r.DeliveryPolicy, ct, r.Urgent, r.Items)));
    [HttpPatch("{id:guid}")] public Task<IActionResult> Update(Guid id, ChangeRequest r, CancellationToken ct) => Change(id, r.ExpectedRevision, "update", r.Text, r.Rule, r.DeliveryPolicy, ct, r.Urgent, r.Items);
    [HttpPost("{id:guid}/pause")] public Task<IActionResult> Pause(Guid id, RevisionRequest r, CancellationToken ct) => Change(id, r.ExpectedRevision, "pause", null, null, null, ct);
    [HttpPost("{id:guid}/resume")] public Task<IActionResult> Resume(Guid id, RevisionRequest r, CancellationToken ct) => Change(id, r.ExpectedRevision, "resume", null, null, null, ct);
    [HttpPost("{id:guid}/skip")] public Task<IActionResult> Skip(Guid id, RevisionRequest r, CancellationToken ct) => Change(id, r.ExpectedRevision, "skip", null, null, null, ct);
    [HttpDelete("{id:guid}")] public async Task<IActionResult> Cancel(Guid id, [FromQuery] int expectedRevision, CancellationToken ct)
    {
        // Mutations always require the revision displayed by the client.
        return await Change(id, expectedRevision, "cancel", null, null, null, ct);
    }
    private Task<IActionResult> Change(Guid id, int revision, string operation, string? text, ReminderRecurrenceRule? rule, string? policy, CancellationToken ct, bool? urgent = null, string[]? items = null) => Safely(async () => ReminderSeriesService.View(await series.ChangeAsync(null, id, revision, operation, text, rule, policy, ct, urgent, items)));
    private async Task<IActionResult> Safely(Func<Task<object>> operation)
    {
        try { return Ok(await operation()); }
        catch (ReminderException e) { return BadRequest(new { code = e.Code, error = e.Message }); }
        catch (InvalidOperationException) { return Conflict(new { code = "revision_conflict", error = "A série mudou. Atualize a tela." }); }
        catch (Exception e) when (e is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { return BadRequest(new { code = "invalid_series", error = "Confira regra, fuso e encerramento da repetição." }); }
    }
}

// Scoped cryptographic proof is required; no anonymous acknowledgement is accepted.
[ApiController, Route("api/reminder-actions"), RequestSizeLimit(8192)]
public sealed class ScopedReminderActionsController(IReminderActionTokens tokens, ReminderActionService actions, AegisDbContext db) : ControllerBase
{
    public sealed record InteractionRequest(string Token, Guid ActionId, int ExpectedRevision, int Generation, string Action, int SnoozeMinutes = 10);
    [HttpPost("{id:guid}")] public async Task<IActionResult> Action(Guid id, InteractionRequest request, CancellationToken ct)
    {
        // A notification can answer or snooze; undoing a "Feito" is a decision made on the screen.
        if (request.Action == "reopen") return BadRequest(new { code = "invalid_action" });
        if (!tokens.TryValidateRecipient(request.Token, id, request.ExpectedRevision, request.Generation, out var recipientNodeId) ||
            !await db.Nodes.AsNoTracking().AnyAsync(n => n.Id == recipientNodeId && n.Enabled && n.RevokedAt == null, ct)) return NotFound();
        try { return Ok(await actions.ApplyAsync(id, new(request.ActionId, request.ExpectedRevision, request.Generation, request.Action, request.SnoozeMinutes), ct)); }
        catch (ReminderException) { return NotFound(); }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_action" }); }
    }
}

/// <summary>The home-screen widget's single read: reminders, trips, a cached copy of the calendar and the newest unread notice; shopping fills the same shape later.</summary>
[ApiController, Route("api/nodes/widget"), Authorize(Policy = "NodeManagement"), ServiceFilter(typeof(NodeApiFilter))]
public sealed class NodeWidgetController(NodeWidgetFeed feed) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await feed.BuildAsync(ct));
}
