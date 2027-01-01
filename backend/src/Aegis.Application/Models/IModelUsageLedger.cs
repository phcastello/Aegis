// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Models;

/// <summary>What one model call consumed. Input is the uncached part; cache reads and writes are separate.</summary>
public sealed record ModelUsageRow(string Purpose, string Provider, string Model, long InputTokens = 0,
    long CacheReadTokens = 0, long CacheWrite5mTokens = 0, long CacheWrite1hTokens = 0, long OutputTokens = 0,
    int WebSearches = 0, bool Succeeded = true);

/// <summary>Writes one small row per model call. Never throws and never waits: a failed write must not touch an answer.</summary>
public interface IModelUsageLedger
{
    void Record(ModelUsageRow row);
}
