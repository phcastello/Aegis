// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
    bool DelegateVideo = false);
