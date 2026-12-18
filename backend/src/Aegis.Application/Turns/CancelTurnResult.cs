// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

public sealed record CancelTurnResult(
    Guid TurnId,
    string Status,
    bool LlmCancellationRequested,
    bool SpeechCancellationRequested);
