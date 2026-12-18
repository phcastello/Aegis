using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Application.Calendar;
using Aegis.Application.Common;
using Aegis.Application.Runtime;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Calendar;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Sentinels;

// Owner rules: warn only about changes that someone else made inside the next 48 hours (or cancellations of such events).
// Changes made by Aegis or by the owner as organizer are ignored. Polling uses incremental sync; the first round only stores a baseline.
public sealed class CalendarChangeSource(ICalendarSyncFeed feed, ICalendarActionOrigins origins, TimeProvider clock,
    ILogger<CalendarChangeSource>? log = null) : ISentinelSource
{
    public const string SourceKind = "google_calendar";
    public const string ChangesSelected = "calendar_changes";
    public const string NoChange = "calendar_no_change";
    public const string Baseline = "calendar_baseline";
    public const string Resynced = "calendar_resynced";
    public const string Unavailable = "calendar_unavailable";
    public const string WindowCapacity = "window_capacity";
    internal const string Marker = "calendar:v1";
    internal static readonly TimeSpan Horizon = TimeSpan.FromHours(48);
    internal static readonly TimeSpan Lookback = TimeSpan.FromDays(1);
    internal const int MaximumEntries = 2000;
    private const int CursorVersion = 1;
    private static readonly string[] AuthenticationCodes =
        ["calendar_not_connected", "calendar_scope_missing", "calendar_list_scope_missing", "calendar_authentication_failed"];

    public string Kind => SourceKind;

    // Changes are final when read; a later round does not recheck them.
    public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
        Task.FromResult<SentinelObservation?>(null);

    // Activation needs a checkpoint without reading the calendar.
    public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
        cursor is null ? Task.FromResult(new SentinelSourceBatch(Marker, [])) : ReadCoreAsync(cursor, ct);

    private async Task<SentinelSourceBatch> ReadCoreAsync(string cursor, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var previous = Parse(cursor);
        try
        {
            var ids = await feed.ListMonitoredCalendarIdsAsync(ct);
            var sync = new Dictionary<string, string>(StringComparer.Ordinal);
            var window = new Dictionary<(string Calendar, string Event), CalendarEntry>();
            foreach (var entry in previous?.Window ?? []) window[(entry.Calendar, entry.Event)] = entry;
            var observations = new List<SentinelObservation>();
            var resynced = false;
            foreach (var id in ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var key = Digest(id);
                var token = previous?.Sync.GetValueOrDefault(key);
                CalendarSyncPage page;
                try
                {
                    page = await feed.SyncEventsAsync(id, token, token is null ? now - Lookback : null, ct);
                }
                catch (CalendarException error) when (error.Code == "calendar_sync_token_expired")
                {
                    // Google dropped the token: this calendar is read again in full and its baseline is stored without notice.
                    resynced = true;
                    page = await feed.SyncEventsAsync(id, null, now - Lookback, ct);
                    token = null;
                }
                catch (CalendarException error) when (error.Code == "calendar_not_found")
                {
                    // The calendar is no longer readable: it leaves the state and no notice is produced for it.
                    continue;
                }
                if (token is null)
                {
                    // A calendar without a token is a baseline (first read or resync): its events only fill the window.
                    foreach (var stale in window.Keys.Where(k => k.Calendar == key).ToArray()) window.Remove(stale);
                    foreach (var item in page.Events) Store(window, key, item, now);
                }
                else
                {
                    foreach (var item in page.Events.OrderBy(e => e.EventId, StringComparer.Ordinal))
                    {
                        window.TryGetValue((key, item.EventId), out var prior);
                        var (from, to) = AegisWindow(item, now);
                        if (Classify(prior, item, now) is { } change && !await origins.IsAegisChangeAsync(id, item.EventId, from, to, ct))
                            observations.Add(Observation(id, key, item, change, prior, now));
                        Store(window, key, item, now);
                    }
                }
                sync[key] = page.NextSyncToken;
            }
            // Entries of calendars that left the list, and events that ended before the lookback, are dropped.
            var kept = window.Where(e => sync.ContainsKey(e.Key.Calendar) && Keeps(e.Value.Start, e.Value.End, now)).Select(e => e.Value).ToList();
            var capacityExceeded = kept.Count > MaximumEntries;
            var state = new CalendarCursor(CursorVersion, sync, kept.OrderBy(e => e.Start).Take(MaximumEntries).ToList());
            var cursorText = JsonSerializer.Serialize(state, Json);
            if (previous is null) return new(cursorText, [], Rebaselined: true, Round: Baseline);
            var round = observations.Count > 0 ? ChangesSelected : resynced ? Resynced : capacityExceeded ? WindowCapacity : NoChange;
            return new(cursorText, observations, Round: round);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CalendarException error) when (AuthenticationCodes.Contains(error.Code))
        {
            throw new SentinelSourceException(error.Code, new SentinelSourceAuthentication(SourceKind));
        }
        catch (Exception error)
        {
            log?.LogWarning("Calendar change source unavailable: {Exception}.", error.GetType().Name);
            // Nothing is emitted and the previous cursor is kept, so the next round repeats this read.
            return new(cursor, [], Round: Unavailable);
        }
    }

    // Owner rules are applied in code. The evaluator only judges the resulting fact.
    internal static ChangeKind? Classify(CalendarEntry? prior, CalendarSyncEvent item, DateTimeOffset now)
    {
        // A deleted item may come without its organizer, so the stored organizer decides for the owner's own events.
        if (item.OrganizerSelf || prior?.OrganizerSelf == true) return null;
        if (item.Cancelled)
            return prior is not null && (InWindow(prior.Start, prior.End, now) || InWindow(item.StartAt, item.EndAt, now))
                ? ChangeKind.Cancelled : null;
        if (item.StartAt is null) return null;
        if (prior is null) return InWindow(item.StartAt, item.EndAt, now) ? ChangeKind.Invitation : null;
        if (!InWindow(prior.Start, prior.End, now) && !InWindow(item.StartAt, item.EndAt, now)) return null;
        if (prior.Start != item.StartAt || prior.End != item.EndAt || prior.AllDay != item.AllDay) return ChangeKind.Time;
        // The stored text is clamped, so the new text is clamped the same way before comparing.
        if (prior.Location != Clamp(item.Location, 120)) return ChangeKind.Location;
        if (prior.Summary != Clamp(item.Summary, 120)) return ChangeKind.Title;
        return null;
    }

    private static bool InWindow(DateTimeOffset? start, DateTimeOffset? end, DateTimeOffset now) =>
        start is { } s && s >= now && s <= now + Horizon || end is { } e && e >= now && e <= now + Horizon;

    // Snapshot keeps every event from the day before now on: an event far ahead must still be known when it moves into the window.
    private static bool Keeps(DateTimeOffset start, DateTimeOffset? end, DateTimeOffset now) =>
        start >= now - Lookback || end is { } e && e >= now - Lookback;

    // Google's updated is the moment of the write. A deleted item may omit it, so the last day is searched instead.
    private static (DateTimeOffset From, DateTimeOffset To) AegisWindow(CalendarSyncEvent item, DateTimeOffset now) =>
        item.Updated == DateTimeOffset.UnixEpoch ? (now - Lookback, now) : (item.Updated - TimeSpan.FromMinutes(5), item.Updated + TimeSpan.FromMinutes(5));

    private static void Store(Dictionary<(string Calendar, string Event), CalendarEntry> window, string key, CalendarSyncEvent item, DateTimeOffset now)
    {
        if (item.Cancelled || item.StartAt is not { } start || !Keeps(start, item.EndAt, now))
        {
            window.Remove((key, item.EventId));
            return;
        }
        window[(key, item.EventId)] = new(key, item.EventId, start, item.EndAt, item.AllDay,
            Clamp(item.Summary, 120), Clamp(item.Location, 120), item.OrganizerSelf, item.Updated);
    }

    private static SentinelObservation Observation(string calendarId, string key, CalendarSyncEvent item, ChangeKind change,
        CalendarEntry? prior, DateTimeOffset now)
    {
        var title = Text(item.Summary, "Sem título", 120);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(RuntimeContextProvider.ReferenceTimeZoneId);
        var text = change switch
        {
            ChangeKind.Invitation => $"Convite novo: {title}, {When(item.StartAt, item.AllDay, zone)}.",
            ChangeKind.Cancelled => $"Cancelado: {title}, estava marcado para {When(prior?.Start ?? item.StartAt, prior?.AllDay ?? item.AllDay, zone)}.",
            ChangeKind.Time => $"Horário alterado: {title}, agora {When(item.StartAt, item.AllDay, zone)}.",
            ChangeKind.Location => $"Local alterado: {title}, agora {Text(item.Location, "sem local", 120)}, {When(item.StartAt, item.AllDay, zone)}.",
            _ => $"Nome alterado para {title}, {When(item.StartAt, item.AllDay, zone)}.",
        };
        return new(ObservationId(key, item), ThreadKey(key, item.EventId), now, title, "", text.Length > 400 ? text[..400] : text,
            null, null);
    }

    private static string When(DateTimeOffset? start, bool allDay, TimeZoneInfo zone)
    {
        if (start is not { } value) return "sem data";
        var local = TimeZoneInfo.ConvertTime(value, zone);
        return allDay ? local.ToString("dd/MM", CultureInfo.InvariantCulture) + " (dia inteiro)"
            : local.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
    }

    // The observation id changes with each version of the event, so one change notifies once.
    private static string ObservationId(string key, CalendarSyncEvent item) =>
        $"calendar:{Digest(key + "\n" + item.EventId)}:{item.Updated.ToString("O", CultureInfo.InvariantCulture)}";

    private static string ThreadKey(string key, string eventId) => "calendar:" + Digest(key + "\n" + eventId);

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static string Text(string? value, string fallback, int maximum)
    {
        var clean = new string((value ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length == 0) return fallback;
        return clean.Length <= maximum ? clean : clean[..maximum].TrimEnd();
    }

    private static string? Clamp(string? value, int maximum) => value is null || value.Length <= maximum ? value : value[..maximum];

    private static CalendarCursor? Parse(string cursor)
    {
        if (cursor == Marker) return null;
        try
        {
            var state = JsonSerializer.Deserialize<CalendarCursor>(cursor, Json);
            return state is { V: CursorVersion, Sync: not null, Window: not null } ? state : null;
        }
        catch (JsonException) { return null; }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public enum ChangeKind { Invitation, Cancelled, Time, Location, Title }

// Compact cursor: the sync token per calendar (keyed by a hash of its id) and the snapshot around the window.
public sealed record CalendarCursor([property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("calendars")] Dictionary<string, string> Sync,
    [property: JsonPropertyName("window")] List<CalendarEntry> Window);

public sealed record CalendarEntry([property: JsonPropertyName("c")] string Calendar, [property: JsonPropertyName("e")] string Event,
    [property: JsonPropertyName("s")] DateTimeOffset Start, [property: JsonPropertyName("en")] DateTimeOffset? End,
    [property: JsonPropertyName("a")] bool AllDay, [property: JsonPropertyName("t")] string? Summary,
    [property: JsonPropertyName("l")] string? Location, [property: JsonPropertyName("org")] bool OrganizerSelf,
    [property: JsonPropertyName("u")] DateTimeOffset Updated);

// Aegis actions on calendar events, recorded by the calendar tools. Used to skip changes that Aegis itself made.
public interface ICalendarActionOrigins
{
    Task<bool> IsAegisChangeAsync(string calendarId, string eventId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

public sealed class CalendarActionOrigins(IAegisDbContext db) : ICalendarActionOrigins
{
    // "primary" is the alias Aegis records for the owner's main calendar, whose real id is an account address the audit does not hold.
    public Task<bool> IsAegisChangeAsync(string calendarId, string eventId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        db.CalendarActionAudits.AsNoTracking().AnyAsync(a => a.Success && (a.CalendarId == calendarId || a.CalendarId == "primary") &&
            a.EventId == eventId && a.CreatedAt >= from && a.CreatedAt <= to, ct);
}
