// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;

namespace Aegis.Application.Models;

public sealed record ModelRequest(
    string Instructions,
    string Input,
    ModelPurpose Purpose = ModelPurpose.Chat,
    IReadOnlyDictionary<string, string>? Metadata = null,
    IReadOnlyList<JsonElement>? InputItems = null,
    IReadOnlyList<JsonElement>? AuditInputItems = null,
    string? ReplyStyleInstructions = null,
    string? Model = null,
    string? ReasoningEffort = null,
    bool Voice = false)
{
    /// <summary>How many leading input items the next turn of the same conversation sends again unchanged.
    /// The items after them belong to this turn only. Null when the caller makes no such promise.</summary>
    public int? StableInputCount { get; init; }

    /// <summary>Owner-facing turn or owner's background research: a provider refusal is answered by another model. Other callers leave it false.</summary>
    public bool AnswerRefusals { get; init; }
}
