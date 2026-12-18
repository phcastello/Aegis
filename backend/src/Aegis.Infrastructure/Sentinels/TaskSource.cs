// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using Aegis.Application.Sentinels;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Sentinels;

// Scheduled tasks: the owner's objective is researched on the public web each round, and only validated new facts are told.
public sealed class TaskSource(ISentinelTaskResearcher researcher, ILogger<TaskSource>? log = null) : IContextualSentinelSource
{
    public const string SourceKind = SentinelTasks.SourceKind;
    // Every round records one of these: FactsSelected, or the reason code of a silent round.
    public const string FactsSelected = "facts_selected";
    // shortcut: three facts per round keeps one round near the worker deadline, raise it if the owner asks for longer digests.
    internal const int MaximumFactsPerRound = 3;
    // The worker rejects notice text over 400 characters, so the joined text must fit.
    private const int MaximumNoticeLength = 400;
    private const string Baseline = "task:v1";

    public string Kind => SourceKind;

    // Activation and resume need a checkpoint without any research.
    public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
        Task.FromResult(new SentinelSourceBatch(cursor ?? Baseline, []));

    public async Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt,
        SentinelSourceContext context, CancellationToken ct)
    {
        if (context.AvailableNotices <= 0) return Silent(cursor, "daily_limit_reached");
        var maximum = Math.Min(context.AvailableNotices, MaximumFactsPerRound);
        SentinelTaskRound round;
        try
        {
            round = await researcher.ResearchAsync(context.Objective, context.RecentNotices, maximum, ct);
        }
        // The cursor stays; the next round asks again.
        catch (SentinelSourceException error) when (error.Message == "sentinel_invalid_task_output")
        {
            return Silent(cursor, "model_output_invalid");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Silent(cursor, "evaluation_timeout");
        }
        catch (Exception error) when (error is not SentinelSourceException { Authentication: not null })
        {
            log?.LogWarning("Scheduled task research failed: {Exception}.", error.GetType().Name);
            return Silent(cursor, "evaluation_failed");
        }

        var now = round.ObservedAt;
        // The round's new facts become one notice: the first carries the text, the rest ride along as told facts.
        var fresh = new List<SentinelTaskFact>();
        var length = 0;
        foreach (var fact in round.Facts)
        {
            if (fresh.Count >= MaximumFactsPerRound) break;
            if (IsKnown(fact.FactKey, fact.MaterialKey, context.RecentNotices) || fresh.Any(item => item.FactKey == fact.FactKey)) continue;
            // The worker refuses longer text, so the notice keeps only the facts that fit.
            if (fresh.Count > 0 && length + fact.Text.Length + 1 > MaximumNoticeLength) break;
            fresh.Add(fact);
            length += fact.Text.Length + 1;
        }
        var notices = new List<SentinelObservation>();
        if (fresh.Count > 0) notices.Add(FactNotice(fresh, now));
        if (round.LoginHelp is { } help && notices.Count < maximum && !context.RecentNotices.Any(known => known.FactKey == help.FactKey))
            notices.Add(Observation(help.FactKey, help.MaterialKey, help.Text, help.Links, now));
        if (notices.Count == 0)
            return Silent(cursor, round.Facts.Count == 0 && round.LoginHelp is null
                ? (round.RejectedFacts > 0 ? "facts_rejected" : "nothing_new")
                : "all_duplicates");
        return new(cursor ?? Baseline, notices, Round: FactsSelected);
    }

    // One notice for all the round's new facts: their texts joined, the links of every fact kept.
    private static SentinelObservation FactNotice(IReadOnlyList<SentinelTaskFact> facts, DateTimeOffset now)
    {
        var first = facts[0];
        var text = string.Join(' ', facts.Select(fact => fact.Text.Trim()));
        var links = facts.SelectMany(fact => fact.Links).DistinctBy(link => link.Url).ToList();
        var notice = Observation(first.FactKey, first.MaterialKey, text, links, now);
        var joined = facts.Skip(1).Select(fact => new SentinelConfirmedFact(fact.FactKey, fact.MaterialKey, fact.Links)).ToList();
        return notice with { JoinedFacts = joined.Count > 0 ? joined : null };
    }

    public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
        Task.FromResult<SentinelObservation?>(null);

    private static bool IsKnown(string factKey, string materialKey, IReadOnlyList<SentinelKnownFact> known) =>
        known.Any(fact => fact.FactKey == factKey && fact.MaterialKey == materialKey);

    private static SentinelObservation Observation(string factKey, string materialKey, string text,
        IReadOnlyList<SentinelEvidenceLink> links, DateTimeOffset now)
    {
        var id = "task:" + Digest(Encoding.UTF8.GetBytes(factKey + "\n" + materialKey));
        return new SentinelObservation(id, factKey, now, "", "", text, null, links.FirstOrDefault()?.Url,
            ConfirmedFact: new(factKey, materialKey, links));
    }

    private static SentinelSourceBatch Silent(string? cursor, string reason) => new(cursor ?? Baseline, [], Round: reason);

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
