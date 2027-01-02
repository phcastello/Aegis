// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;

namespace Aegis.Application.Models;

public sealed record ModelToolRequest(
    ModelRequest Request,
    IReadOnlyList<ModelToolDefinition> Tools,
    int MaxIterations = 4,
    string? PreviousResponseId = null,
    IReadOnlyList<ModelToolOutput>? ToolOutputs = null,
    IReadOnlyList<JsonElement>? InputItems = null,
    IReadOnlyList<JsonElement>? AuditInputItems = null,
    int? NativeSearchActionBudget = null,
    string? ContinuationProvider = null,
    // The research time limit: a provider that reads a response must stop it when this time passes (see ModelToolResponse.ResearchStopped).
    DateTimeOffset? ResearchStopsAt = null);
