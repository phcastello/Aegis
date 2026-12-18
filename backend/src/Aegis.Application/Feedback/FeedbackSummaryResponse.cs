// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Feedback;

public sealed record FeedbackSummaryResponse(
    Guid Id,
    Guid ConversationId,
    Guid MessageId,
    string MessageContent,
    string Rating,
    string? Reason,
    string? Comment,
    string? CorrectedAnswer,
    DateTimeOffset CreatedAt);
