// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
    string? ContinuationProvider = null);
