// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Memory;

public sealed class MemoryExtractionWorker(IServiceScopeFactory scopes, MemoryAutomaticOptions options,
    TimeProvider clock, AegisMetrics metrics, ILogger<MemoryExtractionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan[] Delays = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)];

    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var jobs = scope.ServiceProvider.GetRequiredService<IMemoryExtractionJobStore>();
        var claim = await jobs.ClaimAsync(clock.GetUtcNow(), TimeSpan.FromMinutes(5), ct);
        if (claim is null) return false;
        try
        {
            var source = await jobs.ReadSourceAsync(claim, ct);
            if (source is null)
            {
                await jobs.CompleteAsync(claim, new(0, 0, 0, 0, 0, 0, 0), clock.GetUtcNow(), ct);
                metrics.MemoryExtractionJobsCompleted.Add(1);
                return true;
            }
            // A secret value never reaches a model; the rest of the message is still extracted.
            source = source with { Target = MemorySecretGuard.Redact(source.Target),
                Recent = source.Recent.Select(x => x with { Content = MemorySecretGuard.Redact(x.Content) }).ToArray(),
                Later = source.Later?.Select(x => x with { Content = MemorySecretGuard.Redact(x.Content) }).ToArray() };
            MemoryExtractionSummary summary;
            if (options.ClaimsEnabled)
            {
                var claimIngestion = scope.ServiceProvider.GetRequiredService<MemoryClaimIngestionService>();
                var claimInput = await claimIngestion.BuildInputAsync(source, ct);
                // Claim has already committed. No PostgreSQL transaction remains open during model I/O.
                if (claimInput is null) summary = new(0, 0, 0, 0, 0, 0, 0);
                else
                {
                    var client = scope.ServiceProvider.GetRequiredService<IMemoryClaimExtractionClient>();
                    var claimOutput = await client.ExtractAsync(claimInput, ct);
                    var review = await claimIngestion.ReviewAsync(client, claimInput, claimOutput, ct);
                    summary = await claimIngestion.ApplyAsync(source, claimInput, claimOutput, ct, review);
                }
            }
            else
            {
                var ingestion = scope.ServiceProvider.GetRequiredService<MemoryAutomaticIngestionService>();
                var input = await ingestion.BuildInputAsync(source, ct);
                // Claim has already committed. No PostgreSQL transaction remains open during model I/O.
                var output = await scope.ServiceProvider.GetRequiredService<IMemoryExtractionClient>().ExtractAsync(input, ct);
                summary = await ingestion.ApplyAsync(source, input, output, ct);
            }
            if (await jobs.CompleteAsync(claim, summary, clock.GetUtcNow(), ct))
                metrics.MemoryExtractionJobsCompleted.Add(1);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            var code = e is MemoryExtractionException known ? known.Code : "memory_extraction_unavailable";
            var retryable = e is not MemoryExtractionException knownFailure || knownFailure.Retryable;
            var delay = retryable && claim.Attempt <= Delays.Length ? Delays[claim.Attempt - 1] : (TimeSpan?)null;
            if (await jobs.FailAsync(claim, code, clock.GetUtcNow(), delay, ct))
            {
                if (delay is null) metrics.MemoryExtractionJobsFailed.Add(1);
                else metrics.MemoryExtractionRetries.Add(1);
            }
            logger.LogWarning("Memory extraction failed: {Category}", code);
        }
        return true;
    }

    // Old records get their participants once, from data already stored: no model call, and a restart repeats nothing.
    private async Task LinkLegacyAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await new MemoryLegacyLinker(scope.ServiceProvider.GetRequiredService<AegisDbContext>(), clock)
                .RunAsync(options.OwnerName, 200, ct);
            logger.LogInformation("Memory legacy links: records={Records} participants={Participants} owners={Owners}",
                result.Records, result.Participants, result.Owners);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { logger.LogWarning("Memory legacy linking stopped: memory_legacy_link_failed"); }
    }

    // The first recall of a process takes about a second (query compilation) and hands-free drops it at 250 ms.
    // One local search at start pays that cost before anyone speaks. The result is discarded.
    internal async Task WarmRecallAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var names = await scope.ServiceProvider.GetRequiredService<IMemoryStore>().ListEntityNamesAsync(ct);
            var text = names.FirstOrDefault(x => !x.Entity.IsOwner).Name ?? "memória";
            await scope.ServiceProvider.GetRequiredService<MemoryClaimRetriever>().SearchAsync(
                new([text], [], null, null, null, 12, 3500, AllowEmbedding: false, Automatic: true), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { logger.LogWarning("Memory recall warm-up skipped: memory_unavailable"); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.ClaimsEnabled) await WarmRecallAsync(stoppingToken);
        if (options.ClaimsEnabled) await LinkLegacyAsync(stoppingToken);
        if (!options.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                for (var i = 0; i < 20; i++) if (!await ProcessNextAsync(stoppingToken)) break;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { logger.LogWarning("Memory extraction worker paused: memory_extraction_unavailable"); }
            try { await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
