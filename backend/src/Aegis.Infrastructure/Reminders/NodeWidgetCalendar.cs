// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Globalization;
using Aegis.Application.Calendar;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
namespace Aegis.Infrastructure.Reminders;

/// <summary>
/// The widget's copy of the calendar. The widget asks every few minutes at worst; Google is read at most once per 15 minutes, in one shared read
/// that never runs in a request: a request waits at most two seconds for a first copy and otherwise answers without one. Google down or not
/// connected never reaches the widget as an error.
/// </summary>
public sealed class NodeWidgetCalendar(IServiceScopeFactory scopes, TimeProvider clock, ILogger<NodeWidgetCalendar>? log = null)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15), Retry = TimeSpan.FromMinutes(5), ColdWait = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Lookback = TimeSpan.FromHours(1), Ahead = TimeSpan.FromHours(37);
    private static readonly string[] NotConnected = ["calendar_not_connected", "calendar_scope_missing", "calendar_list_scope_missing"];

    public sealed record Snapshot(DateTimeOffset At, IReadOnlyList<CalendarEventData> Events);

    private readonly object gate = new();
    private Snapshot? last;
    private DateTimeOffset nextRead = DateTimeOffset.MinValue;
    private Task? reading;

    /// <summary>The newest copy (possibly old, when Google fails), or null when there is none yet.</summary>
    public async Task<Snapshot?> ReadAsync(CancellationToken ct)
    {
        Task? wait; Snapshot? have;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (last is { } fresh && now - fresh.At < Fresh) return fresh;
            if (reading is null && now >= nextRead) reading = Task.Run(RefreshAsync, CancellationToken.None);
            wait = reading; have = last;
        }
        if (have is not null || wait is null) return have;
        await Task.WhenAny(wait, Task.Delay(ColdWait, ct));
        lock (gate) return last;
    }

    private async Task RefreshAsync()
    {
        try
        {
            var at = clock.GetUtcNow();
            using var scope = scopes.CreateScope();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Snapshot snapshot;
            try
            {
                var list = await scope.ServiceProvider.GetRequiredService<ICalendarService>()
                    .ListEventsAsync((at - Lookback).ToString("O", CultureInfo.InvariantCulture), (at + Ahead).ToString("O", CultureInfo.InvariantCulture), null, 50, timeout.Token);
                snapshot = new(at, list.Events);
            }
            // Not connected is an answer, not a failure: the widget shows no events, and the next look is 15 minutes away.
            catch (CalendarException e) when (NotConnected.Contains(e.Code)) { snapshot = new(at, []); }
            lock (gate) { last = snapshot; nextRead = at + Fresh; }
        }
        catch (Exception error)
        {
            log?.LogWarning("widget_calendar_read_failed {Type}", error.GetType().Name);
            lock (gate) nextRead = clock.GetUtcNow() + Retry;
        }
        finally { lock (gate) reading = null; }
    }

    /// <summary>What may stand alone on the widget: timed, accepted, busy, ordinary appointments that start from an hour ago to 36 hours ahead.</summary>
    public static IReadOnlyList<object> Select(IEnumerable<CalendarEventData> events, DateTimeOffset now)
    {
        static DateTimeOffset? Moment(string? text) => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
        static string? Clip(string? text, int max) { var t = text?.Trim(); return string.IsNullOrEmpty(t) ? null : t.Length > max ? t[..max] : t; }
        return events
            .Where(e => e.Type == "event" && !e.AllDay && !e.Transparent && !e.SelfDeclined && e.Status != "cancelled" && e.EventType is null or "default" or "fromGmail")
            .Select(e => (Event: e, Start: Moment(e.Start)))
            .Where(x => x.Start is { } s && s >= now - Lookback && s <= now + TimeSpan.FromHours(36))
            .DistinctBy(x => x.Event.ICalUid ?? x.Event.CalendarId + "/" + x.Event.EventId)
            .OrderBy(x => x.Start).ThenBy(x => x.Event.EventId, StringComparer.Ordinal).Take(30)
            .Select(x => (object)new
            {
                id = x.Event.EventId, title = Clip(x.Event.Summary, 120) ?? "Compromisso", start = x.Start!.Value.ToUniversalTime(),
                end = Moment(x.Event.End)?.ToUniversalTime(), location = Clip(x.Event.Location, 120),
                link = x.Event.HtmlLink is { } l && l.StartsWith("https://", StringComparison.Ordinal) ? l : null,
                fromGmail = x.Event.EventType == "fromGmail",
            }).ToArray();
    }
}
