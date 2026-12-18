// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Calendar;

// Which events occupy the owner's time. Shared by the calendar change Sentinel and the chat proposals.
// Callers drop cancelled events; working locations are transparent, so they never occupy time.
public static class CalendarConflicts
{
    public static bool Occupies(DateTimeOffset start, DateTimeOffset end, bool allDay, bool transparent, bool declined, string? eventType) =>
        !allDay && !transparent && !declined && eventType is not ("birthday" or "fromGmail") && end > start;

    public static bool Overlaps(DateTimeOffset aStart, DateTimeOffset aEnd, DateTimeOffset bStart, DateTimeOffset bEnd) =>
        aStart < bEnd && bStart < aEnd;
}
