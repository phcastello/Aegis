namespace Aegis.Infrastructure.Calendar;

// Incremental sync reads (events.list with syncToken). Implemented by GoogleCalendarService with the existing scopes.
public interface ICalendarSyncFeed
{
    // Readable calendars except holiday calendars.
    Task<IReadOnlyList<string>> ListMonitoredCalendarIdsAsync(CancellationToken ct);

    // With syncToken: changes since that token. Without it: a full listing from timeMin. Throws CalendarException
    // "calendar_sync_token_expired" when Google answers 410 Gone.
    Task<CalendarSyncPage> SyncEventsAsync(string calendarId, string? syncToken, DateTimeOffset? timeMin, CancellationToken ct);
}

public sealed record CalendarSyncPage(IReadOnlyList<CalendarSyncEvent> Events, string NextSyncToken);

// StartAt and EndAt are null when Google gave no time (cancelled instances may omit them).
public sealed record CalendarSyncEvent(string EventId, bool Cancelled, bool OrganizerSelf, DateTimeOffset? StartAt,
    DateTimeOffset? EndAt, bool AllDay, string? Summary, string? Location, DateTimeOffset Updated);
