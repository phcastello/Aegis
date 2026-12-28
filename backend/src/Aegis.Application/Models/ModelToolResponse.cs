// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Llm;
using System.Text.Json;

namespace Aegis.Application.Models;

public sealed record ModelToolResponse(
    string Content,
    string Provider,
    string Model,
    ModelPurpose Purpose,
    IReadOnlyList<ModelToolCall> ToolCalls,
    IReadOnlyList<JsonElement> OutputItems,
    string? ResponseId,
    string? MetadataJson,
    LlmRequestAuditData AuditData,
    string? VoiceContinuation = null,
    bool Ignored = false,
    string? DelegatedResearchBrief = null,
    bool DelegatePython = false,
    bool DelegateVideo = false, bool DelegateDeeper = false,
    // The research limit cut this response: only finished searches are kept, and the loop runs one more round without research.
    bool ResearchStopped = false);
