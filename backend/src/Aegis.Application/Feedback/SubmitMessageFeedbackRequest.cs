// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Feedback;

public sealed record SubmitMessageFeedbackRequest(
    string Rating,
    string? Reason = null,
    string? Comment = null,
    string? CorrectedAnswer = null);
