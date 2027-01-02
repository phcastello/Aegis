// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json.Serialization;

namespace Aegis.Application.Turns;

public sealed class ActiveTurn : IDisposable
{
    internal ActiveTurn(Guid turnId, Guid conversationId)
    {
        TurnId = turnId;
        ConversationId = conversationId;
        CreatedAt = DateTimeOffset.UtcNow;
        Cancellation = new CancellationTokenSource();
    }

    internal SpokenAnnouncement? Announcement { get; set; }
    internal List<FinalSpeechSegment> SpeechSegments { get; } = [];
    internal Dictionary<Guid, string> SegmentRequests { get; } = [];
    internal HashSet<Guid> CompletedSegmentRequests { get; } = [];
    public Guid TurnId { get; }
    public Guid ConversationId { get; }
    public Guid? UserMessageId { get; internal set; }
    /// <summary>How the "was this for Aegis?" decision was reached for the accepted turn; null before acceptance.</summary>
    public Aegis.Application.Voice.VoiceDirectionOutcome? Direction { get; internal set; }
    public Guid? AssistantMessageId { get; internal set; }
    public Guid? SpeechRequestId { get; internal set; }
    public string? NativeSpeechRequestId { get; internal set; }
    public TurnStatus Status { get; internal set; } = TurnStatus.Created;
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? TextStartedAt { get; internal set; }
    public DateTimeOffset? TextCompletedAt { get; internal set; }
    public DateTimeOffset? SpeechStartedAt { get; internal set; }
    public DateTimeOffset? CompletedAt { get; internal set; }
    public DateTimeOffset? CancelledAt { get; internal set; }
    public CancellationTokenSource Cancellation { get; }

    public void Dispose() => Cancellation.Dispose();
}

public sealed record FinalSpeechSegment(Guid Id, int Sequence, Guid AssistantMessageId, string Content)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpokenContent { get; init; }
}

/// <summary>Text a typed turn wrote before its first tool: saved at once, and spoken ahead of the rest of the answer.</summary>
internal sealed record SpokenAnnouncement(Guid MessageId, string Text)
{
    public bool Spoken { get; set; }
}
