// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Reminders;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Reminders;

public sealed record SpokenReminderClaim(Guid ReminderId, int Revision, int Generation, Guid ConversationId, Guid MessageId,
    bool RequiresPrivateAudio);

public sealed class SpokenReminderClaims(AegisDbContext db, ReminderInterventionStore transactions, TimeProvider clock,
    ReminderDeliveryContext context)
{
    private const string ClaimMetadataKey = "spokenReminder";
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ElectionWindow = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan AnnouncementSpacing = TimeSpan.FromMinutes(1);

    public async Task<bool> ObserveHomeAsync(Guid nodeId, ReminderHomeObservation observation, CancellationToken ct)
    {
        if (observation.ReminderId == Guid.Empty || observation.Generation < 1 || observation.State is not ("home" or "away" or "unknown"))
            throw new ArgumentException("Observação de presença inválida.");
        if (await ReminderDeliveryContext.FindReferencePhoneAsync(db, ct) != nodeId) return false;
        return await Candidates(clock.GetUtcNow()).AnyAsync(r => r.Id == observation.ReminderId && r.Generation == observation.Generation, ct) &&
            context.Observe(nodeId, observation);
    }

    public async Task<SpokenReminderClaim?> ClaimAsync(Guid nodeId, SpokenReminderActivity? activity, CancellationToken ct)
    {
        if (context.GetSpokenOpportunity() is null)
        {
            context.RecordReason(nodeId, "phone_not_home");
            return null;
        }
        if (activity is not null)
        {
            var maximum = activity.MediaPlaying
                ? ReminderDeliveryContext.MaximumMediaIdleMilliseconds : ReminderDeliveryContext.MaximumIdleMilliseconds;
            if (activity.IdleMilliseconds < 0 || activity.IdleMilliseconds > maximum)
            {
                context.RecordReason(nodeId, "no_recent_activity");
                return null;
            }
            if (activity.IdleMilliseconds > ReminderDeliveryContext.MaximumIdleMilliseconds &&
                !await db.Nodes.AnyAsync(n => n.Id == nodeId &&
                    (n.Platform == NodePlatform.Windows || n.Platform == NodePlatform.Linux), ct))
            {
                context.RecordReason(nodeId, "no_recent_activity");
                return null;
            }
        }
        if (!context.RegisterCandidateIfCurrent(nodeId, activity))
        {
            context.RecordReason(nodeId, "phone_not_home");
            return null;
        }

        var reservation = await transactions.Locked<(SpokenReminderClaim Claim, Guid ReferencePhone)?>(async () =>
        {
            if (await ReminderDeliveryContext.FindReferencePhoneAsync(db, ct) is not { } referencePhone)
            {
                context.RecordReason(nodeId, "no_reference_phone");
                return null;
            }
            var atHome = context.HomeReminders(referencePhone);
            if (atHome.Length == 0)
            {
                context.RecordReason(nodeId, "phone_not_home");
                return null;
            }
            var available = context.AvailableNodes();
            var eligible = await db.Nodes.AsNoTracking().Where(n => available.Contains(n.Id) && n.Enabled && n.RevokedAt == null && n.ReceiveReminders &&
                db.NodeCapabilities.Any(c => c.NodeId == n.Id && c.Name == "audio.input" && c.Version >= 1) &&
                db.NodeCapabilities.Any(c => c.NodeId == n.Id && c.Name == "audio.output" && c.Version >= 1)).ToListAsync(ct);

            var now = clock.GetUtcNow();
            if (await HasRecentClaimAsync(now, ct))
            {
                context.RecordReason(nodeId, "announcement_spacing");
                return null;
            }

            var nextId = await Candidates(now).Where(r => atHome.Contains(r.Id) && r.TriggeredAt <= now - ElectionWindow)
                .OrderBy(r => r.DueAtUtc).ThenBy(r => r.Id)
                .Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
            if (nextId is not { } id)
            {
                context.RecordReason(nodeId, "no_due_reminder");
                return null;
            }

            // Serialize against acknowledge, snooze and cancellation before publishing the notice.
            var locked = db.Database.IsNpgsql()
                ? (await db.Reminders.FromSqlInterpolated($"SELECT * FROM reminders WHERE \"Id\" = {id} FOR UPDATE SKIP LOCKED")
                    .AsNoTracking().ToListAsync(ct)).SingleOrDefault()
                : await db.Reminders.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);

            now = clock.GetUtcNow();
            if (locked is null || locked.TriggeredAt > now - ElectionWindow ||
                !await Candidates(now).AnyAsync(r => r.Id == id, ct))
            {
                context.RecordReason(nodeId, "no_due_reminder");
                return null;
            }
            var winner = context.Winner(id, locked.Generation, referencePhone, eligible);
            if (winner is null)
            {
                context.RecordReason(nodeId, "no_eligible_device");
                return null;
            }
            if (winner.Value.NodeId != nodeId)
            {
                context.RecordReason(nodeId, "other_device_chosen");
                return null;
            }

            var conversation = await PrimaryConversationService.GetOrCreateLockedAsync(db, ct);
            var message = conversation.AddProactiveMessage(SpokenReminderMessage.Prefix + LiteralMarkdown(locked.Announcement()), now);
            message.AttachAuditData(null, null, null, JsonSerializer.Serialize(new
            {
                spokenReminder = new { reminderId = id, locked.Generation, nodeId }
            }));
            db.ChatMessages.Add(message);
            // The announcement counts as observed: "já fiz" right after it must find the task without a list first.
            var key = id.ToString();
            foreach (var old in await db.ToolContextEntries.Where(e => e.ConversationId == conversation.Id && e.Scope == "reminder" && e.Key == key && e.ReplacedAt == null).ToListAsync(ct)) old.Replace(now);
            db.ToolContextEntries.Add(new ToolContextEntry(conversation.Id, "reminder", "reminder_reference", key,
                JsonSerializer.Serialize(ReminderService.View(locked), ReminderRecurrenceRule.JsonOptions), "spoken_reminder", now.AddMinutes(30), now));
            // The message is also the durable claim. Losing the HTTP response still leaves the visual delivery available.
            return (new(id, locked.Revision, locked.Generation, conversation.Id, message.Id, winner.Value.RequiresPrivateAudio), referencePhone);
        }, ct);
        if (reservation is not { } completed) return null;
        var claim = completed.Claim;
        context.RecordReason(nodeId, null);
        var requiresPrivateAudio = context.CompleteSpokenOpportunity(claim.ReminderId, claim.Generation, completed.ReferencePhone);
        // The home report can expire or become stricter while the reservation commits.
        return requiresPrivateAudio is { } currentPolicy
            ? claim with { RequiresPrivateAudio = claim.RequiresPrivateAudio || currentPolicy }
            : null;
    }

    private IQueryable<Reminder> Candidates(DateTimeOffset now)
    {
        var cutoff = now - Freshness;
        return db.Reminders.AsNoTracking().Where(r => r.AcknowledgedAt == null && r.TriggeredAt != null &&
            r.DueAtUtc > cutoff && r.DueAtUtc <= now && (r.DeliveryUntil == null || r.DeliveryUntil > now) &&
            r.Status != ReminderStatus.Cancelled && r.Status != ReminderStatus.Paused);
    }

    private async Task<bool> HasRecentClaimAsync(DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now - AnnouncementSpacing;
        var metadata = await db.ChatMessages.AsNoTracking().Where(m => m.IsProactive && m.CreatedAt > cutoff && m.MetadataJson != null &&
            db.Conversations.Any(c => c.Id == m.ConversationId && c.IsPrimary)).Select(m => m.MetadataJson!).ToArrayAsync(ct);

        // Spacing exceeds the eligibility window, so it also prevents duplicate claims for the same occurrence after a retry or restart.
        // A released claim (playback failed, or a test sentence) does not count.
        foreach (var json in metadata)
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(ClaimMetadataKey, out var notice) &&
                !(notice.ValueKind == JsonValueKind.Object && notice.TryGetProperty("released", out var released) && released.ValueKind == JsonValueKind.True))
                return true;
        }
        return false;
    }

    // Reasons a device (computer or phone) reports itself; the server cannot see these gates.
    public static readonly IReadOnlySet<string> DeviceReasons = new HashSet<string>
    {
        "spoken_off", "session_not_active", "no_recent_activity", "do_not_disturb", "output_muted", "output_unavailable",
        "private_audio_required", "playback_failed", "in_call", "hands_free_open", "background_blocked"
    };

    // A failed playback releases the claim, so the next attempt is not held back for the announcement spacing.
    public async Task ReportAsync(Guid nodeId, string reason, Guid? messageId, CancellationToken ct)
    {
        context.RecordReason(nodeId, reason);
        if (messageId is not { } id) return;
        await transactions.Locked(async () =>
        {
            var message = await db.ChatMessages.SingleOrDefaultAsync(m => m.Id == id && m.IsProactive, ct);
            if (message?.MetadataJson is not { } json || JsonNode.Parse(json) is not JsonObject root ||
                root[ClaimMetadataKey] is not JsonObject notice || !Guid.TryParse((string?)notice["nodeId"], out var owner) || owner != nodeId)
                return false;
            notice["released"] = true;
            message.AttachAuditData(message.Model, message.PromptSnapshot, message.RuntimeContextSnapshot, root.ToJsonString());
            return true;
        }, ct);
    }

    // Test sentence for "Testar agora": a released message, so it never blocks a real reminder.
    public async Task<(Guid? MessageId, string? Reason)> CreateTestAsync(Guid nodeId, CancellationToken ct)
    {
        if (await ReminderDeliveryContext.FindReferencePhoneAsync(db, ct) is null) return (null, "no_reference_phone");
        var id = await transactions.Locked<Guid>(async () =>
        {
            var conversation = await PrimaryConversationService.GetOrCreateLockedAsync(db, ct);
            var message = conversation.AddProactiveMessage(SpokenReminderMessage.Prefix + "teste do lembrete falado.", clock.GetUtcNow());
            message.AttachAuditData(null, null, null, JsonSerializer.Serialize(new
            {
                spokenReminder = new { reminderId = Guid.NewGuid(), Generation = 1, nodeId, released = true }
            }));
            db.ChatMessages.Add(message);
            return message.Id;
        }, ct);
        return (id, null);
    }

    private static string LiteralMarkdown(string text)
    {
        var normalized = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var content = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (character is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '<' or '>') content.Append('\\');
            content.Append(character);
        }
        return content.ToString();
    }
}
