// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Llm;

public sealed class LlmRequestException(
    string message,
    LlmRequestAuditData auditData,
    Exception? innerException = null) : Exception(message, innerException)
{
    public LlmRequestAuditData AuditData { get; } = auditData;
    public bool PreventFallback { get; init; }
}
