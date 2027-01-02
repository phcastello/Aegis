// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

public sealed class SentinelSourceState
{
    public Guid SentinelId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? Cursor { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
}
