// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

/// <summary>One call to a paid model API: counts only, never text or identifiers of content.
/// Input tokens are the uncached part; the cache columns are disjoint from it (Anthropic's own split).</summary>
public sealed class ModelUsageEntry
{
    public long Id { get; init; }
    public DateTimeOffset At { get; init; }
    public string Purpose { get; init; } = "other";
    public string Provider { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public long InputTokens { get; init; }
    public long CacheReadTokens { get; init; }
    public long CacheWrite5mTokens { get; init; }
    public long CacheWrite1hTokens { get; init; }
    public long OutputTokens { get; init; }
    public int WebSearches { get; init; }
    public bool Succeeded { get; init; } = true;
}
