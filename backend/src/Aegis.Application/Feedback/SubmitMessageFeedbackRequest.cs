// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Feedback;

public sealed record SubmitMessageFeedbackRequest(
    string Rating,
    string? Reason = null,
    string? Comment = null,
    string? CorrectedAnswer = null);
