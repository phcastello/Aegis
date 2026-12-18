// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain.Entities;

public sealed class SentinelSourceState
{
    public Guid SentinelId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? Cursor { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
}
