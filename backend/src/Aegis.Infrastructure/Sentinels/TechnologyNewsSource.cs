using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Sentinels;

namespace Aegis.Infrastructure.Sentinels;

public sealed class TechnologyNewsSource(ITechnologyNewsFeedReader feeds, ITechnologyNewsSelector selector,
    TimeProvider clock) : IContextualSentinelSource
{
    public const string SourceKind = "technology_news";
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
        if (context.AvailableNotices <= 0)
            return new(cursor ?? Baseline, []);
        var now = clock.GetUtcNow();
        var articles = (await feeds.ReadAsync(now, ct)).Where(a => a.PublishedAt >= now - Freshness && a.PublishedAt <= now)
            .OrderBy(a => a.Url, StringComparer.Ordinal).ToArray();
        if (articles.Select(a => a.OriginGroup).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2)
            return new(cursor ?? Baseline, []);
        var snapshot = "news:v1:" + Digest(JsonSerializer.SerializeToUtf8Bytes(articles));
        if (cursor == snapshot) return new(snapshot, []);

        var maximum = Math.Min(context.AvailableNotices, MaximumDailyNotices);
        var stories = await selector.SelectAsync(context.Objective, articles, context.RecentNotices, now, maximum, ct);
        var notices = stories.Take(maximum).Select(story =>
        {
            var links = story.Sources.Select(article => new SentinelEvidenceLink(article.Publisher, article.OriginGroup, article.Url)).ToArray();
            var id = "story:" + Digest(Encoding.UTF8.GetBytes(story.FactKey + "\n" + story.MaterialKey));
            return new SentinelObservation(id, story.FactKey, story.ObservedAt, story.Title, "", story.Summary, null,
                links.FirstOrDefault()?.Url, ConfirmedFact: new(story.FactKey, story.MaterialKey, links, story.SpeechText));
        }).ToArray();
        return new(snapshot, notices);
    }

    public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
        Task.FromResult<SentinelObservation?>(null);

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
