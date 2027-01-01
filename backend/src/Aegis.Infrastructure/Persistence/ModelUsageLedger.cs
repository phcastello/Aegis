// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Models;
using Aegis.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Persistence;

/// <summary>One row per model call, written off the answer's path. Rows older than 13 months are removed once a day.</summary>
public sealed class ModelUsageLedger(IServiceScopeFactory scopes, ILogger<ModelUsageLedger> logger,
    TimeProvider? clock = null) : IModelUsageLedger
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(396);
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private DateTimeOffset nextPrune;

    public void Record(ModelUsageRow row) => _ = WriteAsync(row);

    // Awaitable for tests; never throws.
    internal async Task<bool> WriteAsync(ModelUsageRow row)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AegisDbContext>();
            var now = time.GetUtcNow();
            db.ModelUsage.Add(new ModelUsageEntry
            {
                At = now, Purpose = Clip(row.Purpose, 40), Provider = Clip(row.Provider, 20), Model = Clip(row.Model, 80),
                InputTokens = row.InputTokens, CacheReadTokens = row.CacheReadTokens, CacheWrite5mTokens = row.CacheWrite5mTokens,
                CacheWrite1hTokens = row.CacheWrite1hTokens, OutputTokens = row.OutputTokens, WebSearches = row.WebSearches,
                Succeeded = row.Succeeded
            });
            await db.SaveChangesAsync(timeout.Token);
            if (now >= nextPrune)
            {
                nextPrune = now.AddDays(1);
                var limit = now - Retention;
                await db.ModelUsage.Where(item => item.At < limit).ExecuteDeleteAsync(timeout.Token);
            }
            return true;
        }
        catch (Exception exception)
        {
            // A missing usage row must never suppress an answer. Log the type only.
            logger.LogWarning("Model usage write failed: {ErrorType}", exception.GetType().Name);
            return false;
        }
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..length];
}
