// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public sealed class SendMessageRequest
{
    public Guid? TurnId { get; init; }

    public Guid? ConversationId { get; init; }

    public Guid? ReplyToMessageId { get; init; }
    // Edit and resend: the user message with this id and everything after it is replaced.
    public Guid? ReplaceMessageId { get; init; }

    public string? Origin { get; init; }
    // IANA zone of the device that sent the message; unknown or missing behaves as before.
    public string? TimeZoneId { get; init; }

    public Guid? VoiceSessionId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsHandsFree => Origin == "hands_free";

    public bool AllowSilentIgnore { get; init; }

    public bool VoiceSegments { get; init; }
    /// <summary>Typed chat with auto-speak: the text written before the first tool is saved and sent at once so it can be spoken.</summary>
    public bool SpeakAnnouncement { get; init; }
    public bool IncludeWebResearchSources { get; init; }

    public Aegis.Application.Voice.VoicePlaybackInterruption? InterruptedPlayback { get; init; }

    public VoiceGenerationInterruption? InterruptedGeneration { get; init; }

    public Guid? InterruptionReceipt { get; init; }
    public Guid? ResearchJobId { get; init; }

    public string Content { get; init; } = string.Empty;
    public IReadOnlyList<ChatAttachmentRequest>? Attachments { get; init; }
    public IReadOnlyList<Guid>? AttachmentUploadIds { get; init; }
    public IReadOnlyList<string>? AttachmentLinks { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasAttachments => Attachments is { Count: > 0 } || AttachmentUploadIds is { Count: > 0 } || AttachmentLinks is { Count: > 0 };

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasMessage => !string.IsNullOrWhiteSpace(Content) || HasAttachments;
}

/// <summary>A new utterance cut off a voice turn before any audio was played.
/// Prior content is only a fallback when the server no longer has its receipt.</summary>
public sealed record VoiceGenerationInterruption(Guid TurnId, string? PreviousContent = null);
