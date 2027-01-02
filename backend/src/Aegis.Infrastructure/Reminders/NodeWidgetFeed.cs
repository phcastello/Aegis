// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Reminders;
using Aegis.Application.Trips;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Sentinels;
using Aegis.Infrastructure.Trips;
using Microsoft.EntityFrameworkCore;
namespace Aegis.Infrastructure.Reminders;

/// <summary>What the Android home-screen widget reads: one answer with a fixed shape. The shopping list is one field of it, never another route.</summary>
public sealed class NodeWidgetFeed(AegisDbContext db, TimeProvider clock, NodeWidgetCalendar calendar)
{
    public const int MaximumReminders = 60;
    // The same naming the API uses, so a reminder serialised here has the fields of the Reminders screen.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public static readonly TimeSpan ReminderHorizon = TimeSpan.FromHours(36), NoticeWindow = TimeSpan.FromHours(6), TripLookback = TimeSpan.FromHours(1);

    public async Task<object> BuildAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var horizon = now + ReminderHorizon;
        // The shopping list has a field of its own: it is never also a line of "reminders" (the same row the chat and the screen edit, see ReminderStore.FindShoppingListAsync).
        var list = await db.Reminders.AsNoTracking().Where(Reminder.OpenExpression)
            .Where(r => r.Text == Reminder.ShoppingTitle && r.SeriesId == null && r.DueAtUtc == Reminder.NoDue).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).FirstOrDefaultAsync(ct);
        var listId = list?.Id ?? Guid.Empty;
        // Open rows that are not waiting for a place, scheduled at most 36 h ahead. Rang and failed first, then by time; untimed ones last.
        var rows = await db.Reminders.AsNoTracking().Where(Reminder.OpenExpression)
            .Where(r => r.Id != listId && r.WaitRuleId == null && (r.DueAtUtc <= horizon || r.DueAtUtc == Reminder.NoDue))
            .OrderBy(r => r.TriggeredAt != null || r.Status == ReminderStatus.Failed ? 0 : r.DueAtUtc == Reminder.NoDue ? 2 : 1)
            .ThenBy(r => r.DueAtUtc).ThenBy(r => r.Id).Take(MaximumReminders).ToArrayAsync(ct);
        // A trip's own notices ("Hora de ir...") are the trip card, not a second line: each carries the item it belongs to.
        var items = await db.TripItems.AsNoTracking().ToArrayAsync(ct);
        var owners = items.SelectMany(i => TripStore.Read(i).Select(n => (n.Id, Item: i.Id, n.Kind))).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        // Events: null when there is no copy yet, so the phone keeps the ones it has. Reading Google is the cache's business, never this request's.
        var copy = await calendar.ReadAsync(ct);
        return new
        {
            now, reminders = rows.Select(r => Shape(r, owners)), shopping = Shopping(list), trips = Trips(items, now),
            events = copy is null ? null : NodeWidgetCalendar.Select(copy.Events, now), eventsAt = copy?.At, notice = await NoticeAsync(now, ct),
        };
    }

    // The items as the list keeps them (ticked ones last), by their full text: that text is what the phone sends back to tick one. Null while there is no list.
    private static object? Shopping(Reminder? list) => list is null ? null : new { id = list.Id, items = list.ItemsShown.Select(i => new { text = i.Text, done = i.Done }).ToArray() };

    private static object Shape(Reminder r, Dictionary<Guid, (Guid Id, Guid Item, string Kind)> owners)
    {
        var node = JsonSerializer.SerializeToNode(ReminderService.View(r), Web)!.AsObject();
        if (owners.TryGetValue(r.Id, out var owner)) { node["tripItemId"] = owner.Item; node["tripNotice"] = owner.Kind; }
        return node;
    }

    private static DateTimeOffset? StartOf(TripItem i) { try { return TripRules.StartsAt(i); } catch (Exception e) when (e is ArgumentException or FormatException) { return null; } }

    // Items that have an hour and start from an hour ago to 36 hours ahead. No booking code and nothing from the e-mail: the widget never needs them.
    private static object[] Trips(IEnumerable<TripItem> items, DateTimeOffset now) => items.Where(i => !i.Cancelled).Select(i => (Item: i, Start: StartOf(i))).Where(x => x.Start is { } s && s >= now - TripLookback && s <= now + ReminderHorizon).OrderBy(x => x.Start).ThenBy(x => x.Item.Id).Take(30).Select(x => (object)new
    {
        id = x.Item.Id, kind = x.Item.Kind, title = x.Item.Title, place = x.Item.Place, details = x.Item.Details, startsLocal = x.Item.StartsLocal,
        startZone = x.Item.StartZone, startsAt = x.Start!.Value.ToUniversalTime(), leadMinutes = x.Item.LeadMinutes, check = x.Item.Check,
    }).ToArray();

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
