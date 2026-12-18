// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Feedback;

public interface IMessageFeedbackService
{
    Task<MessageFeedbackResponse> SubmitFeedbackAsync(
        Guid messageId,
        SubmitMessageFeedbackRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FeedbackSummaryResponse>> GetRecentFeedbackAsync(
        int limit = 50,
        CancellationToken cancellationToken = default);

    Task<FeedbackDetailResponse?> GetFeedbackDetailAsync(
        Guid feedbackId,
        CancellationToken cancellationToken = default);
}
