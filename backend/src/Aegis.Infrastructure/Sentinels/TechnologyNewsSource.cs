// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Sentinels;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Sentinels;

public sealed class TechnologyNewsSource(ITechnologyNewsFeedReader feeds, ITechnologyNewsSelector selector,
    TimeProvider clock, ILogger<TechnologyNewsSource>? log = null) : IContextualSentinelSource
{
    public const string SourceKind = "technology_news";
    // Every round records one of these: StoriesSelected, or the reason code of a silent round.
    public const string StoriesSelected = "stories_selected";
    // Decisions of the round outcome use this thread, so they never count as a notice or a known fact.
    public const string RoundThread = "news_round";
    internal const int MaximumDailyNotices = 2;
    internal static readonly TimeSpan Freshness = TimeSpan.FromHours(48);
    private const string Baseline = "news:baseline";

    public string Kind => SourceKind;

    // Activation and resume need a checkpoint without reading any external sources.
    public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
        Task.FromResult(new SentinelSourceBatch(cursor ?? Baseline, []));

    public async Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt,
        SentinelSourceContext context, CancellationToken ct)
    {
        if (context.AvailableNotices <= 0) return Silent(cursor, "daily_limit_reached");
        var now = clock.GetUtcNow();
        TechnologyNewsArticle[] articles;
        try
        {
            articles = (await feeds.ReadAsync(now, ct)).Where(a => a.PublishedAt >= now - Freshness && a.PublishedAt <= now)
                .OrderBy(a => a.Url, StringComparer.Ordinal).ToArray();
        }
        catch (SentinelSourceException error) when (error.Message == "feeds_unavailable")
        {
            return Silent(cursor, "feeds_unavailable");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Silent(cursor, "evaluation_timeout");
        }
        catch (Exception error) when (error is not SentinelSourceException { Authentication: not null })
        {
            log?.LogWarning("Technology news feed read failed: {Exception}.", error.GetType().Name);
            return Silent(cursor, "evaluation_failed");
        }
        if (articles.Length == 0) return Silent(cursor, "no_fresh_articles");
        var snapshot = "news:v2:" + Digest(JsonSerializer.SerializeToUtf8Bytes(articles));
        if (cursor == snapshot) return Silent(snapshot, "unchanged_snapshot");

        var maximum = Math.Min(context.AvailableNotices, MaximumDailyNotices);
        TechnologyNewsSelection selection;
        try
        {
            selection = await selector.SelectAsync(context.Objective, articles, context.RecentNotices, now, maximum, ct);
        }
        // The cursor stays, so the next round asks the model again for the same articles.
        catch (SentinelSourceException error) when (error.Message == "sentinel_invalid_news_selection")
        {
            return Silent(cursor, "model_output_invalid");
        }
        // The worker's two-minute deadline; a real shutdown cancels the worker's own save right after this returns.
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Silent(cursor, "evaluation_timeout");
        }
        catch (Exception error) when (error is not SentinelSourceException { Authentication: not null })
        {
            log?.LogWarning("Technology news selection failed: {Exception}.", error.GetType().Name);
            return Silent(cursor, "evaluation_failed");
        }
        var notices = selection.Stories.Take(maximum).Select(story =>
        {
            var links = story.Sources.Select(article => new SentinelEvidenceLink(article.Publisher, article.OriginGroup, article.Url)).ToArray();
            var id = "story:" + Digest(Encoding.UTF8.GetBytes(story.FactKey + "\n" + story.MaterialKey));
            return new SentinelObservation(id, story.FactKey, story.ObservedAt, story.Title, "", story.Summary, null,
                links.FirstOrDefault()?.Url, ConfirmedFact: new(story.FactKey, story.MaterialKey, links));
        }).ToArray();
        if (notices.Length == 0) return Silent(snapshot, selection.SilentReason ?? "nothing_proposed");
        return new(snapshot, notices, Round: StoriesSelected);
    }

    public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
        Task.FromResult<SentinelObservation?>(null);

    private static SentinelSourceBatch Silent(string? cursor, string reason) => new(cursor ?? Baseline, [], Round: reason);

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
