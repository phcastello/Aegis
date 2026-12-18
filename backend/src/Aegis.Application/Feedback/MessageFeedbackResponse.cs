// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Feedback;

public sealed record MessageFeedbackResponse(
    Guid Id,
    Guid ConversationId,
    Guid MessageId,
    string Rating,
    string? Reason,
    string? Comment,
    string? CorrectedAnswer,
    DateTimeOffset CreatedAt);
