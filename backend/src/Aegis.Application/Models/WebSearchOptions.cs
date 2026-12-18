// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Models;

public sealed class WebSearchOptions
{
    public const string SectionName = "AegisWebSearch";
    public bool Enabled { get; set; } = true;
    public int MaxSearchActionsPerTurn { get; set; } = 20;
}
