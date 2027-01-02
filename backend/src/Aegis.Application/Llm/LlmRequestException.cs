// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Llm;

public sealed class LlmRequestException(
    string message,
    LlmRequestAuditData auditData,
    Exception? innerException = null) : Exception(message, innerException)
{
    public LlmRequestAuditData AuditData { get; } = auditData;
    public bool PreventFallback { get; init; }
}
