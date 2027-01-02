// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Llm;

namespace Aegis.Application.Models;

public sealed record ModelStreamChunk(
    string? Content,
    bool IsDone,
    string? Provider = null,
    string? Model = null,
    ModelPurpose? Purpose = null,
    string? MetadataJson = null,
    LlmRequestAuditData? AuditData = null,
    ToolStatus? ToolStatus = null,
    string? VoiceContinuation = null,
    string? FinalSpeechSegment = null,
    bool Ignored = false,
    IReadOnlyList<WebResearchSourceCount>? WebResearchSources = null,
    string? DelegatedResearchBrief = null,
    bool DelegatePython = false,
    bool DelegateVideo = false, bool DelegateDeeper = false,
    bool Refused = false);
