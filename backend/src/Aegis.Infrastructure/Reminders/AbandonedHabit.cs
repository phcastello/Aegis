// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
namespace Aegis.Infrastructure.Reminders;

// v0.11.0 delivery 7: a series that rang 5 or more times with no "Feito", the oldest 5+ days ago, gets one fixed question in the chat.
public static class AbandonedHabit
{
    public const int Rings = 5;
    public static readonly TimeSpan Age = TimeSpan.FromDays(5);

    public static async Task<bool> AskIfAbandonedAsync(AegisDbContext db, Guid seriesId, DateTimeOffset now, CancellationToken ct)
    {
        var series = await db.Set<ReminderSeries>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null || series.Status != "active" || series.HabitAskedAt is not null) return false;
        // Cancelled by him does not count; expired by the next ring does (silence). "Answered" = Feito, or an OK from before v0.11.0 (acknowledged with no Vi stamp). A Vi, an expiry or silence is not.
        var answered = await db.Reminders.AsNoTracking().Where(r => r.SeriesId == seriesId && (r.DoneAt != null || r.AcknowledgedAt != null && r.SeenAt == null))
            .MaxAsync(r => (DateTimeOffset?)r.DueAtUtc, ct);
        var rang = db.Reminders.AsNoTracking().Where(r => r.SeriesId == seriesId && r.TriggeredAt != null && (r.Status != ReminderStatus.Cancelled || r.ExpiredAt != null) && (answered == null || r.DueAtUtc > answered));
        if (await rang.CountAsync(ct) < Rings || now - await rang.MinAsync(r => r.TriggeredAt!.Value, ct) < Age) return false;

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var tracked = await db.Set<ReminderSeries>().SingleAsync(s => s.Id == seriesId, ct);
        if (tracked.HabitAskedAt is not null) return false;
        tracked.AskHabit(now);
        var content = $"\"{series.Text}\" está há dias sem Feito. Pauso?";
        var conversation = await PrimaryConversationService.GetOrCreateLockedAsync(db, ct);
        var message = conversation.AddProactiveMessage(content, now);
        message.AttachAuditData(null, null, null, SentinelNotificationPreview.FromHeadline("Hábito sem Feito", content).ToMetadataJson());
        db.ChatMessages.Add(message);
        db.Set<ProactiveNotification>().Add(new() { ConversationId = conversation.Id, MessageId = message.Id, CreatedAt = now, NextAttemptAt = now });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }
}
