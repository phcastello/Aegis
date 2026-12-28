// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Llm;

namespace Aegis.Application.Models;

public sealed record ModelCompletionResponse(
    string Content,
    string Provider,
    string Model,
    ModelPurpose Purpose,
    string? MetadataJson,
    LlmRequestAuditData AuditData,
    string? VoiceContinuation = null,
    bool Ignored = false,
    string? DelegatedResearchBrief = null,
    bool DelegatePython = false,
    bool DelegateVideo = false, bool DelegateDeeper = false);
