// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public sealed record ConversationTitleJob(
    Guid ConversationId,
    string UserContent,
    string AssistantContent);
