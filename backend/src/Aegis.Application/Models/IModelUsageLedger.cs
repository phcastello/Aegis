// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Models;

/// <summary>What one model call consumed. Input is the uncached part; cache reads and writes are separate.</summary>
public sealed record ModelUsageRow(string Purpose, string Provider, string Model, long InputTokens = 0,
    long CacheReadTokens = 0, long CacheWriteTokens = 0, long OutputTokens = 0,
    int WebSearches = 0, bool Succeeded = true);

/// <summary>Writes one small row per model call. Never throws and never waits: a failed write must not touch an answer.</summary>
public interface IModelUsageLedger
{
    void Record(ModelUsageRow row);
}

/// <summary>One started call. If it ends (stop, timeout, transport or stream error) before a row was written, it writes an empty failed one
/// or the usage already received, so no started call goes missing. <see cref="Finish"/> marks a call that completed without any usage to count.</summary>
public sealed class ModelUsageCall(IModelUsageLedger? ledger, string purpose, string provider, string model)
{
    private bool written;

    public void Record(ModelUsageRow row)
    {
        written = true;
        ledger?.Record(row);
    }

    public void Finish() => written = true;

    public void Abandon(ModelUsageRow? received = null)
    {
        if (!written) Record(received ?? new(purpose, provider, model, Succeeded: false));
    }
}
