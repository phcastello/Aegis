// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

/// <summary>Registration result plus the upstream speech request superseded by this turn.</summary>
public sealed record TurnRegistrationInfo(ActiveTurn Turn, string? SupersededNativeSpeechRequestId, IReadOnlyList<string>? SupersededSegmentRequestIds = null);
