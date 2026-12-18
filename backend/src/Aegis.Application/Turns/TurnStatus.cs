// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

public enum TurnStatus
{
    Created,
    GeneratingText,
    TextCompleted,
    RequestingSpeech,
    StreamingAudio,
    Completed,
    Cancelling,
    Cancelled,
    Failed
}
