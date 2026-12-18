// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Turns;

/// <summary>Atomic cancellation outcome plus the native request that must be stopped upstream.</summary>
public sealed record TurnCancellationInfo(
    CancelTurnResult Result,
    string? NativeSpeechRequestId,
    IReadOnlyList<string>? SegmentNativeSpeechRequestIds = null);
