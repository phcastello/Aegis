// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Voice;

public interface IAegisSpeechClient
{
    Task<SpeechStreamResponse> StreamSpeechAsync(SpeechRequest request, CancellationToken cancellationToken = default);
    Task CancelAsync(string nativeSpeechRequestId, CancellationToken cancellationToken = default);
    Task<SpeechServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}
