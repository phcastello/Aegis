// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Infrastructure.Calendar;

// Incremental sync reads (events.list with syncToken) and the ACL check. Implemented by GoogleCalendarService.
public interface ICalendarSyncFeed
{
    // Readable calendars except holiday calendars.
    Task<IReadOnlyList<MonitoredCalendar>> ListMonitoredCalendarsAsync(CancellationToken ct);

    // With syncToken: changes since that token. Without it: a full listing bounded by timeMin/timeMax, nearest first.
    // Throws CalendarException "calendar_sync_token_expired" when Google answers 410 Gone.
    Task<CalendarSyncPage> SyncEventsAsync(string calendarId, string? syncToken, DateTimeOffset? timeMin, DateTimeOffset? timeMax, CancellationToken ct);

    // True when someone other than the account holder has writer or owner access (ACL read; needs calendar.acls.readonly).
    Task<bool> OthersCanWriteAsync(string calendarId, CancellationToken ct);
}

public sealed record MonitoredCalendar(string CalendarId, bool Owned);

// NextSyncToken is null when the page cap was reached (Truncated) or Google gave none; the next round then reads in full.
public sealed record CalendarSyncPage(IReadOnlyList<CalendarSyncEvent> Events, string? NextSyncToken, bool Truncated = false);

// StartAt and EndAt are null when Google gave no time (cancelled instances may omit them).
public sealed record CalendarSyncEvent(string EventId, bool Cancelled, bool OrganizerSelf, DateTimeOffset? StartAt,
    DateTimeOffset? EndAt, bool AllDay, string? Summary, string? Location, DateTimeOffset Updated, string? RecurringEventId = null,
    bool Transparent = false, bool SelfDeclined = false, string? EventType = null, string? ICalUid = null);
