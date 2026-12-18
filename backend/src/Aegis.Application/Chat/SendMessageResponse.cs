// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public sealed record SendMessageResponse(
    Guid ConversationId,
    string? ConversationTitle,
    string? TitleSource,
    ChatMessageResponse Message,
    string? VoiceContinuation = null);
