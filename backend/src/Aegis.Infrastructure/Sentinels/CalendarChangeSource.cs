// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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

// Owner rules: warn about changes made by someone else in the next 48 hours (or cancellations of such events).
// Changes made by Aegis are always ignored. Events organized by the owner are ignored only on calendars the owner owns
// and where nobody else has write access (Google does not say who changed an event). Polling uses incremental sync;
// the first read of a calendar only stores its state. A full read runs when there is no token, every 24 hours, or after a 410.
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
    public const string WindowTruncated = "calendar_window_truncated";
    public const string AclUnknown = "calendar_acl_unknown";
    internal const string Marker = "calendar:v1";
    internal static readonly TimeSpan Horizon = TimeSpan.FromHours(48);
    internal static readonly TimeSpan Lookback = TimeSpan.FromDays(1);
    // Events further ahead than this are not stored; a full read every FullRefresh brings in the ones that moved into range.
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(60);
    internal static readonly TimeSpan FullRefresh = TimeSpan.FromHours(24);
    internal static readonly TimeSpan AclRefresh = TimeSpan.FromHours(6);
    // Equal to the most a read can return (20 pages of 250), so everything read is kept; a smaller cap would make the rest look new.
    internal const int MaximumEntries = 5000;
    private const int CursorVersion = 2;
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
            var calendars = await feed.ListMonitoredCalendarsAsync(ct);
            var sync = new Dictionary<string, string>(StringComparer.Ordinal);
            var full = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            var acl = new Dictionary<string, CalendarAclState>(StringComparer.Ordinal);
            var window = new Dictionary<(string Calendar, string Event), CalendarEntry>();
            foreach (var entry in previous?.Window ?? []) window[(entry.Calendar, entry.Event)] = entry;
            var pending = new List<PendingChange>();
            var resynced = false;
            var truncated = false;
            var aclDiagnostics = new List<string>();
            var owned = new HashSet<string>(StringComparer.Ordinal);
            foreach (var calendar in calendars.DistinctBy(c => c.CalendarId).OrderBy(c => c.CalendarId, StringComparer.Ordinal))
            {
                var id = calendar.CalendarId;
                var key = Digest(id);
                var token = previous?.Sync.GetValueOrDefault(key);
                DateTimeOffset? lastFull = previous?.Full is { } fulls && fulls.TryGetValue(key, out var at) ? at : null;
                var silent = lastFull is null;
                var fullRead = token is null || lastFull is null || now - lastFull.Value >= FullRefresh;
                CalendarSyncPage page;
                try
                {
                    page = fullRead
                        ? await feed.SyncEventsAsync(id, null, now - Lookback, now + Retention, ct)
                        : await feed.SyncEventsAsync(id, token, null, null, ct);
                }
                catch (CalendarException error) when (error.Code == "calendar_sync_token_expired")
                {
                    // Google dropped the token: this calendar is read again in full and its events are stored without notice.
                    resynced = true;
                    silent = true;
                    fullRead = true;
                    try { page = await feed.SyncEventsAsync(id, null, now - Lookback, now + Retention, ct); }
                    catch (CalendarException again) when (again.Code == "calendar_not_found") { continue; }
                }
                catch (CalendarException error) when (error.Code == "calendar_not_found")
                {
                    // The calendar is no longer readable: it leaves the state and only this calendar is skipped.
                    continue;
                }
                CalendarAclState? aclState = null;
                if (calendar.Owned) owned.Add(key);
                if (calendar.Owned)
                {
                    aclState = await AclStateAsync(id, key, previous?.Acl is { } acls && acls.TryGetValue(key, out var cached) ? cached : null, now, ct);
                    acl[key] = aclState;
                    if (aclState.Unknown is not null && !aclState.Reported) aclDiagnostics.Add(key);
                }
                // Owner-organized events are skipped only when the owner's own calendar has no other writer (case d).
                var skipOwnerOrganized = calendar.Owned && aclState?.Writers == false;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in page.Events.OrderBy(e => e.EventId, StringComparer.Ordinal))
                {
                    seen.Add(item.EventId);
                    window.TryGetValue((key, item.EventId), out var prior);
                    if (!silent && Classify(prior, item, now, skipOwnerOrganized) is { } change)
                    {
                        var (from, to) = AegisWindow(item, now);
                        if (!await origins.IsAegisChangeAsync(id, item.EventId, from, to, ct))
                            pending.Add(new(key, item, change, prior));
                    }
                    Store(window, key, item, now);
                }
                // A full read lists every event in range, so entries it no longer returns have left the range.
                if (fullRead && !page.Truncated)
                    foreach (var stale in window.Keys.Where(k => k.Calendar == key && !seen.Contains(k.Event)).ToArray()) window.Remove(stale);
                truncated |= page.Truncated;
                if (page.NextSyncToken is { } next && !page.Truncated) sync[key] = next;
                full[key] = fullRead ? now : lastFull!.Value;
            }
            var observations = Group(pending, window, owned, now);
            // Entries of calendars that left the list, or were skipped, are dropped.
            var kept = window.Where(e => full.ContainsKey(e.Key.Calendar) && Keeps(e.Value.Start, e.Value.End, now)).Select(e => e.Value).ToList();
            var capacityExceeded = kept.Count > MaximumEntries;
            var round = previous is null ? Baseline
                : observations.Count > 0 ? ChangesSelected
                : resynced ? Resynced
                : truncated ? WindowTruncated
                : aclDiagnostics.Count > 0 ? AclUnknown
                : capacityExceeded ? WindowCapacity
                : NoChange;
            // The ACL diagnostic is recorded once: it is marked reported only in the round that names it.
            if (round == AclUnknown) foreach (var key in aclDiagnostics) acl[key] = acl[key] with { Reported = true };
            var state = new CalendarCursor(CursorVersion, sync, kept.OrderBy(e => e.Start).Take(MaximumEntries).ToList(), full, acl);
            var cursorText = JsonSerializer.Serialize(state, Json);
            if (previous is null) return new(cursorText, [], Rebaselined: true, Round: Baseline);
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

    // The ACL answer is cached for AclRefresh. Any failure (missing scope, 403, other) is "unknown", which notifies like "others can write".
    private async Task<CalendarAclState> AclStateAsync(string calendarId, string key, CalendarAclState? cached, DateTimeOffset now, CancellationToken ct)
    {
        if (cached is not null && now - cached.At < AclRefresh) return cached;
        bool? writers = null;
        string? unknown = null;
        try { writers = await feed.OthersCanWriteAsync(calendarId, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            unknown = error is CalendarException calendarError ? calendarError.Code : error.GetType().Name;
            log?.LogWarning("Calendar ACL unknown: {Reason}.", unknown);
        }
        return new(writers, unknown, now, unknown is not null && unknown == cached?.Unknown && cached.Reported);
    }

    // Owner rules are applied in code. The evaluator only judges the resulting fact.
    internal static ChangeKind? Classify(CalendarEntry? prior, CalendarSyncEvent item, DateTimeOffset now, bool skipOwnerOrganized = true)
    {
        // A deleted item may come without its organizer, so the stored organizer decides for the owner's own events.
        if (skipOwnerOrganized && (item.OrganizerSelf || prior?.OrganizerSelf == true)) return null;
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

    // Snapshot keeps events from the day before now up to Retention ahead; a full read refreshes the far ones.
    private static bool Keeps(DateTimeOffset start, DateTimeOffset? end, DateTimeOffset now) =>
        (end ?? start) >= now - Lookback && start <= now + Retention;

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
            Clamp(item.Summary, 120), Clamp(item.Location, 120), item.OrganizerSelf, item.Updated, item.Transparent, item.SelfDeclined, item.EventType, item.ICalUid);
    }

    // Changes of one recurring series with the same kind in the same round become one observation for the series.
    private static List<SentinelObservation> Group(List<PendingChange> pending, Dictionary<(string Calendar, string Event), CalendarEntry> window,
        HashSet<string> owned, DateTimeOffset now)
    {
        var result = new List<SentinelObservation>();
        foreach (var group in pending.GroupBy(p => (p.Key, Id: p.Item.RecurringEventId ?? p.Item.EventId, p.Change)))
        {
            var items = group.OrderBy(p => p.Item.StartAt).ToList();
            result.Add(items.Count == 1 || items[0].Item.RecurringEventId is null
                ? Observation(items[0], now, Conflict(items[0], window, owned))
                : SeriesObservation(group.Key.Key, group.Key.Id, group.Key.Change, items, now));
        }
        return result;
    }

    // Names the first owned-calendar snapshot event that overlaps a new or moved event in an owned calendar. Recurring series do not get this note.
    private static (CalendarEntry Entry, bool More)? Conflict(PendingChange change, Dictionary<(string Calendar, string Event), CalendarEntry> window,
        HashSet<string> owned)
    {
        var item = change.Item;
        if (!owned.Contains(change.Key) || change.Change is not (ChangeKind.Invitation or ChangeKind.Time) || item.StartAt is not { } start || item.EndAt is not { } end) return null;
        if (!CalendarConflicts.Occupies(start, end, item.AllDay, item.Transparent, item.SelfDeclined, item.EventType)) return null;
        var found = window.Values.Where(f => owned.Contains(f.Calendar) && f.Event != item.EventId && (item.ICalUid is null || f.ICalUid != item.ICalUid) && f.End is { } fe &&
            CalendarConflicts.Occupies(f.Start, fe, f.AllDay, f.Transparent, f.SelfDeclined, f.EventType) &&
            CalendarConflicts.Overlaps(start, end, f.Start, fe)).OrderBy(f => f.Start).ToList();
        return found.Count == 0 ? null : (found[0], found.Count > 1);
    }

    private static SentinelObservation Observation(PendingChange change, DateTimeOffset now, (CalendarEntry Entry, bool More)? conflict)
    {
        var item = change.Item;
        var title = Text(item.Summary, "Sem título", 120);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(RuntimeContextProvider.ReferenceTimeZoneId);
        var text = change.Change switch
        {
            ChangeKind.Invitation => $"Convite novo: {title}, {When(item.StartAt, item.AllDay, zone)}.",
            ChangeKind.Cancelled => $"Cancelado: {title}, estava marcado para {When(change.Prior?.Start ?? item.StartAt, change.Prior?.AllDay ?? item.AllDay, zone)}.",
            ChangeKind.Time => $"Horário alterado: {title}, agora {When(item.StartAt, item.AllDay, zone)}.",
            ChangeKind.Location => $"Local alterado: {title}, agora {Text(item.Location, "sem local", 120)}, {When(item.StartAt, item.AllDay, zone)}.",
            _ => $"Nome alterado para {title}, {When(item.StartAt, item.AllDay, zone)}.",
        };
        if (conflict is { } c) text += $" Conflita com {Text(c.Entry.Summary, "Sem título", 120)}, {When(c.Entry.Start, false, zone)}{(c.More ? "; há outros no mesmo horário" : "")}.";
        return new(ObservationId(change.Key, item), ThreadKey(change.Key, item.EventId), now, title, "", Limit(text),
            null, null);
    }

    private static SentinelObservation SeriesObservation(string key, string seriesId, ChangeKind change, List<PendingChange> items, DateTimeOffset now)
    {
        var first = items[0];
        var title = Text(first.Item.Summary, "Sem título", 120);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(RuntimeContextProvider.ReferenceTimeZoneId);
        var label = change switch
        {
            ChangeKind.Invitation => "Convites novos",
            ChangeKind.Cancelled => "Cancelamentos",
            ChangeKind.Time => "Horários alterados",
            ChangeKind.Location => "Locais alterados",
            _ => "Nomes alterados",
        };
        var at = change == ChangeKind.Cancelled ? first.Prior?.Start ?? first.Item.StartAt : first.Item.StartAt;
        var allDay = change == ChangeKind.Cancelled ? first.Prior?.AllDay ?? first.Item.AllDay : first.Item.AllDay;
        var text = $"{label}: {title}, {items.Count} ocorrências; a primeira {When(at, allDay, zone)}.";
        var updated = items.Max(p => p.Item.Updated);
        return new($"calendar:{Digest(key + "\n" + seriesId + "\n" + change)}:{updated.ToString("O", CultureInfo.InvariantCulture)}",
            ThreadKey(key, seriesId), now, title, "", Limit(text), null, null);
    }

    private static string Limit(string text) => text.Length > 400 ? text[..400] : text;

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

    private sealed record PendingChange(string Key, CalendarSyncEvent Item, ChangeKind Change, CalendarEntry? Prior);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public enum ChangeKind { Invitation, Cancelled, Time, Location, Title }

// Compact cursor: the sync token per calendar (keyed by a hash of its id), the last full read per calendar,
// the ACL answer per owned calendar, and the snapshot of events around the window.
public sealed record CalendarCursor([property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("calendars")] Dictionary<string, string> Sync,
    [property: JsonPropertyName("window")] List<CalendarEntry> Window,
    [property: JsonPropertyName("full")] Dictionary<string, DateTimeOffset>? Full = null,
    [property: JsonPropertyName("acl")] Dictionary<string, CalendarAclState>? Acl = null);

public sealed record CalendarAclState([property: JsonPropertyName("w")] bool? Writers,
    [property: JsonPropertyName("u")] string? Unknown, [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("r")] bool Reported);

public sealed record CalendarEntry([property: JsonPropertyName("c")] string Calendar, [property: JsonPropertyName("e")] string Event,
    [property: JsonPropertyName("s")] DateTimeOffset Start, [property: JsonPropertyName("en")] DateTimeOffset? End,
    [property: JsonPropertyName("a")] bool AllDay, [property: JsonPropertyName("t")] string? Summary,
    [property: JsonPropertyName("l")] string? Location, [property: JsonPropertyName("org")] bool OrganizerSelf,
    [property: JsonPropertyName("u")] DateTimeOffset Updated, [property: JsonPropertyName("tr")] bool Transparent = false,
    [property: JsonPropertyName("sd")] bool SelfDeclined = false, [property: JsonPropertyName("ty")] string? EventType = null, [property: JsonPropertyName("i")] string? ICalUid = null);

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
