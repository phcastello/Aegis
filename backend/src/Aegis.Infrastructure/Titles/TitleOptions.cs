// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Infrastructure.Titles;

public sealed class TitleOptions
{
    public const string SectionName = "AegisTitle";
    public const string DefaultModel = "gpt-6-luna";

    public string Model { get; set; } = DefaultModel;
    public string ReasoningEffort { get; set; } = "none";
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxOutputTokens { get; set; } = 64;
}
