// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text;
using System.Text.Json;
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
                    (n.Platform == NodePlatform.Windows || n.Platform == NodePlatform.Linux), ct)) return null;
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
            var message = conversation.AddProactiveMessage(SpokenReminderMessage.Prefix + LiteralMarkdown(locked.Text), now);
            message.AttachAuditData(null, null, null, JsonSerializer.Serialize(new
            {
                spokenReminder = new { reminderId = id, locked.Generation, nodeId }
            }));
            db.ChatMessages.Add(message);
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
        var recent = db.ChatMessages.AsNoTracking().Where(m => m.IsProactive && m.CreatedAt > cutoff && m.MetadataJson != null &&
            db.Conversations.Any(c => c.Id == m.ConversationId && c.IsPrimary));

        // Spacing exceeds the eligibility window, so it also prevents duplicate claims for the same occurrence after a retry or restart.
        if (db.Database.IsNpgsql())
            return await recent.AnyAsync(m => EF.Functions.JsonExists(m.MetadataJson!, ClaimMetadataKey), ct);

        var metadata = await recent.Select(m => m.MetadataJson!).ToArrayAsync(ct);
        foreach (var json in metadata)
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(ClaimMetadataKey, out _))
                return true;
        }
        return false;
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
