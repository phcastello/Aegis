// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Llm;

public sealed record LlmRequestAuditData(
    string Provider,
    string Model,
    bool Success,
    long DurationMilliseconds,
    string RequestPayloadJson,
    int? HttpStatusCode,
    string? ResponseBody,
    string? FailureReason,
    string? ErrorType);
