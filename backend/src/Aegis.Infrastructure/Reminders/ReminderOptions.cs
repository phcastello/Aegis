// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Infrastructure.Reminders;

public sealed class ReminderOptions
{
    public int PollSeconds { get; set; } = 5;
}
