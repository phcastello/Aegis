// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Models;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Persistence;

/// <summary>What the paid model calls consumed, by purpose. Cost is an estimate from list prices; calls of an unpriced model add no cost.</summary>
public sealed record ModelUsagePeriod(string Key, DateTimeOffset FromUtc, decimal CostUsd, IReadOnlyList<ModelUsageLine> Lines);

public sealed record ModelUsageLine(string Purpose, long Calls, long Tokens, long CacheReadTokens, long OutputTokens, int WebSearches,
    decimal CostUsd, long UnpricedCalls, long Failures);

public sealed record ModelUsageReport(IReadOnlyList<ModelUsagePeriod> Periods, string Estimate)
{
    public const string EstimateNote = "Estimativa pelos preços públicos dos provedores; não inclui impostos nem descontos.";

    /// <summary>Today (since local midnight), the last 7 days and the last 30 days.</summary>
    public static async Task<ModelUsageReport> ReadAsync(AegisDbContext db, DateTimeOffset now, DateTimeOffset todayStart,
        CancellationToken cancellationToken = default)
    {
        var periods = new List<ModelUsagePeriod>();
        foreach (var (key, start) in new[] { ("today", todayStart), ("days7", now.AddDays(-7)), ("days30", now.AddDays(-30)) })
        {
            // Npgsql refuses a timestamptz parameter with an offset other than zero; the local midnight has -03:00.
            var from = start.ToUniversalTime();
            var groups = await db.ModelUsage.AsNoTracking().Where(item => item.At >= from)
                .GroupBy(item => new { item.Purpose, item.Model })
                .Select(group => new
                {
                    group.Key.Purpose, group.Key.Model, Calls = group.LongCount(),
                    Input = group.Sum(item => item.InputTokens), Read = group.Sum(item => item.CacheReadTokens),
                    Write = group.Sum(item => item.CacheWriteTokens),
                    Output = group.Sum(item => item.OutputTokens), Searches = group.Sum(item => item.WebSearches),
                    Failures = group.LongCount(item => !item.Succeeded)
                }).ToListAsync(cancellationToken);
            var lines = groups.GroupBy(item => item.Purpose).Select(purpose =>
            {
                var priced = purpose.Select(item => (item, cost: ModelPricing.Cost(item.Model, item.Input, item.Read, item.Write, item.Output, item.Searches))).ToList();
                return new ModelUsageLine(purpose.Key, purpose.Sum(item => item.Calls),
                    purpose.Sum(item => item.Input + item.Read + item.Write), purpose.Sum(item => item.Read), purpose.Sum(item => item.Output),
                    purpose.Sum(item => item.Searches), priced.Sum(pair => pair.cost ?? 0), priced.Where(pair => pair.cost is null).Sum(pair => pair.item.Calls),
                    purpose.Sum(item => item.Failures));
            }).OrderByDescending(line => line.CostUsd).ThenByDescending(line => line.Tokens).ToList();
            periods.Add(new ModelUsagePeriod(key, from, lines.Sum(line => line.CostUsd), lines));
        }
        return new ModelUsageReport(periods, EstimateNote);
    }
}
