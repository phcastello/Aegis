// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
    bool DelegateVideo = false,
    bool Refused = false);
