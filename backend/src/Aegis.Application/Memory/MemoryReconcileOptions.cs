// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Memory;

public sealed class MemoryReconcileOptions
{
    // Zero disables periodic reconciliation; startup reconciliation still runs.
    public int IntervalMinutes { get; set; } = 30;
}
