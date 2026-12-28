// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

public interface IActiveTurnRegistry
{
    IDisposable TrackPendingTurn(Guid turnId, Guid conversationId, CancellationTokenSource cancellation, VoiceGenerationReceipt? receipt = null);
    VoiceGenerationReceipt? ReadVoiceGeneration(Guid turnId, Guid sessionId, Guid? destination);
    VoiceGenerationHandoff BeginVoiceGenerationHandoff(Guid turnId, Guid sessionId, Guid? destination, CancellationToken cancellationToken = default);
    ActiveTurn Register(Guid turnId, Guid conversationId);
    TurnRegistrationInfo RegisterAndGetSuperseded(Guid turnId, Guid conversationId);
    // Speech of a saved message: owns its own speech but never supersedes the conversation's answer.
    ActiveTurn RegisterPlayback(Guid turnId, Guid conversationId);
    ActiveTurn? Find(Guid turnId);
    ActiveTurn? FindBySpeechRequest(Guid speechRequestId);
    bool IsCurrent(Guid conversationId, Guid turnId);
    bool IsActive(Guid turnId);
    bool TryTransition(Guid turnId, TurnStatus expected, TurnStatus next);
    bool TryAuthorizeSpeechSegment(Guid turnId, FinalSpeechSegment segment);
    FinalSpeechSegment? FindSpeechSegment(Guid turnId, Guid segmentId);
    bool TryBeginSegmentSpeech(Guid turnId, Guid segmentId, Guid speechRequestId, string nativeRequestId);
    bool CompleteSegmentSpeech(Guid speechRequestId);
    bool TrySetAnnouncement(Guid turnId, Guid messageId, string text);
    void MarkAnnouncementSpoken(Guid conversationId, Guid messageId);
    string? SpokenAnnouncementText(Guid turnId);
    bool TrySetTextCompleted(Guid turnId, Guid assistantMessageId);
    bool TryBeginSpeech(Guid turnId, Guid speechRequestId, string nativeSpeechRequestId);
    bool TrySetStreamingAudio(Guid turnId, Guid speechRequestId);
    bool TryCompleteWithoutSpeech(Guid turnId);
    void Fail(Guid turnId);
    void Complete(Guid turnId);
    TurnCancellationInfo CancelAndGetInfo(Guid turnId, string reason, CancellationToken cancellationToken = default);
    /// <summary>True once the server began to shut down: turns cancelled from then on were not stopped by the owner.</summary>
    bool IsStopping { get; }
    IReadOnlyList<TurnCancellationInfo> BeginShutdownAndCancelAll(string reason);
    Task<CancelTurnResult> CancelAsync(Guid turnId, string reason, CancellationToken cancellationToken = default);
    Task CancelAllAsync(string reason, CancellationToken cancellationToken = default);
}
