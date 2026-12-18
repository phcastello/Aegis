// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

/// <summary>Atomic cancellation outcome plus the native request that must be stopped upstream.</summary>
public sealed record TurnCancellationInfo(
    CancelTurnResult Result,
    string? NativeSpeechRequestId,
    IReadOnlyList<string>? SegmentNativeSpeechRequestIds = null);
