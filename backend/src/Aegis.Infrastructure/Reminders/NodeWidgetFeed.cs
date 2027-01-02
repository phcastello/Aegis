// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Reminders;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
namespace Aegis.Infrastructure.Reminders;

/// <summary>What the Android home-screen widget reads: one answer with a fixed shape. Trips, calendar and shopping join as more fields later, never as another route.</summary>
public sealed class NodeWidgetFeed(AegisDbContext db, TimeProvider clock)
{
    public const int MaximumReminders = 60;
    public static readonly TimeSpan ReminderHorizon = TimeSpan.FromHours(36), NoticeWindow = TimeSpan.FromHours(6);

    public async Task<object> BuildAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var horizon = now + ReminderHorizon;
        // Open rows that are not waiting for a place, scheduled at most 36 h ahead. Rang and failed first, then by time; untimed ones last.
        var rows = await db.Reminders.AsNoTracking().Where(Reminder.OpenExpression)
            .Where(r => r.WaitRuleId == null && (r.DueAtUtc <= horizon || r.DueAtUtc == Reminder.NoDue))
            .OrderBy(r => r.TriggeredAt != null || r.Status == ReminderStatus.Failed ? 0 : r.DueAtUtc == Reminder.NoDue ? 2 : 1)
            .ThenBy(r => r.DueAtUtc).ThenBy(r => r.Id).Take(MaximumReminders).ToArrayAsync(ct);
        return new { now, reminders = rows.Select(ReminderService.View), shopping = (object?)null, trips = Array.Empty<object>(), events = Array.Empty<object>(), eventsAt = (DateTimeOffset?)null, notice = await NoticeAsync(now, ct) };
    }

    // The newest proactive message that was sent as a notification in the last 6 h and is still unread: same title and body as the notification.
    // A proactive message with no notification row (a spoken reminder's record) is not a notice: it would show a made-up line about a reminder already on the widget.
    private async Task<object?> NoticeAsync(DateTimeOffset now, CancellationToken ct)
    {
        var since = now - NoticeWindow;
        var row = await (from m in db.ChatMessages.AsNoTracking()
                         join c in db.Conversations.AsNoTracking() on m.ConversationId equals c.Id
                         where m.IsProactive && m.CreatedAt >= since && m.CreatedAt <= now && c.DeletedAt == null && m.ProactiveSequence > c.ReadProactiveSequence
                               && db.Set<ProactiveNotification>().Any(n => n.MessageId == m.Id)
                         orderby m.CreatedAt descending, m.Id
                         select new { m.Id, m.ConversationId, m.MetadataJson, m.CreatedAt }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var preview = SentinelNotificationPreview.ReadMetadata(row.MetadataJson);
        return new { conversationId = row.ConversationId, messageId = row.Id, title = preview?.Title ?? "Aegis", body = preview?.Body ?? "Nova mensagem da Aegis", at = row.CreatedAt };
    }
}
