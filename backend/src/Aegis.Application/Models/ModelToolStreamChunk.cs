// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Llm;
using System.Text.Json;

namespace Aegis.Application.Models;

public sealed record ModelToolStreamChunk(
    string? Content,
    bool IsDone,
    IReadOnlyList<ModelToolCall> ToolCalls,
    IReadOnlyList<JsonElement> OutputItems,
    string? ResponseId = null,
    string? Provider = null,
    string? Model = null,
    ModelPurpose? Purpose = null,
    string? MetadataJson = null,
    LlmRequestAuditData? AuditData = null,
    string? FinalSpeechSegment = null,
    ToolStatus? ToolStatus = null,
    IReadOnlyList<WebResearchSourceCount>? WebResearchSources = null,
    ModelRefusal? Refusal = null,
    string? EarlyIntent = null,
    bool ResearchStopped = false);

/// <summary>A safety refusal of the provider. <see cref="Reply"/> is what the owner reads and hears in its place.</summary>
public sealed record ModelRefusal(string? Category, string Reply);
