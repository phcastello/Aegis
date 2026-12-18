// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Models;

public sealed class WebSearchOptions
{
    public const string SectionName = "AegisWebSearch";
    public bool Enabled { get; set; } = true;
    public int MaxSearchActionsPerTurn { get; set; } = 20;
}
