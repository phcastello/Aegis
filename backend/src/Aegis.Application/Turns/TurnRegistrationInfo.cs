// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Turns;

/// <summary>Registration result plus the upstream speech request superseded by this turn.</summary>
public sealed record TurnRegistrationInfo(ActiveTurn Turn, string? SupersededNativeSpeechRequestId, IReadOnlyList<string>? SupersededSegmentRequestIds = null);
