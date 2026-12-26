// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Email;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Sentinels;

public sealed class SentinelWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SentinelWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                for (var i = 0; i < 8; i++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (!await scope.ServiceProvider.GetRequiredService<SentinelProcessor>().ProcessNextAsync(ct)) break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch { log.LogWarning("Sentinel run deferred. Pending observations remain recoverable."); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), clock, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }
}

public sealed class SentinelProcessor(AegisDbContext db, ReminderInterventionStore transactions,
    IEnumerable<ISentinelSource> connectors, ISentinelEvaluator evaluator, TimeProvider clock,
    ISentinelNotificationPreviewGenerator? previews = null, ISentinelDigestWriter? digests = null,
    ILogger<SentinelProcessor>? log = null, GmailSenderRuleStore? senderRules = null, IEmailService? email = null)
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(3);
    // The initiative thinks, researches and judges in one round: it gets a longer limit and a lease that outlasts it.
    private static readonly TimeSpan InitiativeLease = InitiativeSource.RoundLimit + TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan GmailDigestWindow = TimeSpan.FromMinutes(15);
    private const int MaximumDigestItems = 64;
    private const int MaximumWaitingFacts = 8;
    private const int MaximumSpeechLength = 400;
    // Reason of a notice queued because the follow-up did not come. A follow-up still cancels it until it is delivered.
    private const string FollowUpMissing = "follow_up_missing";
    private readonly Dictionary<string, ISentinelSource> sources = connectors.ToDictionary(s => s.Kind, StringComparer.Ordinal);

    private sealed record Claim(Guid Id, Guid Token, string Objective, bool IsGeneral, bool Poll, bool FlushGmailDigest,
        IReadOnlyList<SentinelSourceState> Sources, SentinelDecision? Recheck);
    private sealed record Result(SentinelObservation Observation, SentinelAssessment Assessment,
        string? RecheckedObservationId = null, SentinelNotificationPreview? Preview = null);
    private sealed record NewsNotice(SentinelDecision Decision, string Content, string Summary, SentinelNotificationPreview Preview,
        List<SentinelDecision> Told);
    private sealed record SourceResult(string Kind, SentinelSourceBatch? Batch, IReadOnlyList<Result> Results, SourceFailure? Failure);
    private sealed record SourceFailure(string Kind, string Code, SentinelSourceAuthentication? Authentication = null)
    {
        public string? ReconnectUrl => Authentication?.ReconnectUrl is
            { IsAbsoluteUri: true, Scheme: "https" or "http", UserInfo: "" } url ? url.AbsoluteUri : null;
    }
    private sealed record RecheckResult(Result? Result, string? Reason, bool Retry, SourceFailure? Failure = null);
    private sealed record DigestDraft(Guid[] Ids, IReadOnlyList<SentinelDigestLine> Lines);

    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        var claim = await ClaimAsync(ct);
        if (claim is null) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(claim.Sources.Any(s => s.Kind == InitiativeSource.SourceKind) ? InitiativeSource.RoundLimit : TimeSpan.FromMinutes(2));
        var polling = new List<SourceResult>();
        RecheckResult? recheck = null;
        var drafts = new List<DigestDraft>();
        if (claim.Poll)
        {
            foreach (var source in claim.Sources)
                polling.Add(await PollAsync(claim, source, deadline.Token, ct));
        }
        else if (claim.Recheck is { } pending)
        {
            recheck = await RecheckAsync(claim, pending, deadline.Token, ct);
        }
        else if (claim.FlushGmailDigest && digests is not null)
        {
            // The text is written before the commit: no transaction or lock spans model I/O.
            var deliver = await SelectGmailDigestAsync(claim.Id, clock.GetUtcNow(), track: false, deadline.Token);
            foreach (var items in deliver.Chunk(MaximumDigestItems).Where(chunk => chunk.Length is >= 2 and <= SentinelDigestWriter.MaximumItems))
            {
                try
                {
                    if (await digests.WriteAsync(items.Select(item => item.PendingSummary!).ToArray(), deadline.Token) is { } lines)
                        drafts.Add(new(items.Select(item => item.Id).ToArray(), lines));
                }
                // Whatever fails in the writer, the digest is still delivered with one paragraph per notice.
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
        }
        await CommitAsync(claim, polling, recheck, drafts, ct);
        return true;
    }

    private Task<Claim?> ClaimAsync(CancellationToken ct) =>
        transactions.Locked<Claim?>(async () =>
        {
            var now = clock.GetUtcNow();
            var digestCutoff = now - GmailDigestWindow;
            var readyDigests = db.SentinelDecisions.Where(d => d.PendingSummary != null && d.DecidedAt <= digestCutoff);
            var sentinel = await db.Sentinels.Where(s => (s.Status == "active" || s.Status == SentinelService.GeneralActiveStatus ||
                s.Status == SentinelService.TimedActiveStatus || s.Status == SentinelService.NewsActiveStatus) &&
                (s.EndsAt == null || s.EndsAt > now) &&
                (s.LeaseUntil == null || s.LeaseUntil <= now) &&
                (s.NextRunAt <= now || s.LeaseUntil != null ||
                 db.SentinelDecisions.Any(d => d.SentinelId == s.Id && d.RecheckAt <= now) ||
                 (s.IsGeneral && readyDigests.Any(d => d.SentinelId == s.Id))))
                .OrderBy(s => s.NextRunAt).ThenBy(s => s.IsGeneral).ThenBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (sentinel is null) return null;
            var flush = sentinel.IsGeneral && await readyDigests.AnyAsync(d => d.SentinelId == sentinel.Id, ct);
            var pending = flush ? null : await db.SentinelDecisions.AsNoTracking()
                .Where(d => d.SentinelId == sentinel.Id && d.RecheckAt <= now)
                .OrderBy(d => d.RecheckAt).ThenBy(d => d.Id).FirstOrDefaultAsync(ct);
            // A wait for a follow-up is judged only after a due poll has read the e-mails that may have ended it.
            if (pending?.Reason == SentinelEvaluator.AwaitingFollowUp && sentinel.NextRunAt <= now) pending = null;
            var poll = !flush && pending is null;
            if (poll) sentinel.NextRunAt = now.AddMinutes(sentinel.IntervalMinutes);
            var rows = await db.SentinelSourceStates.AsNoTracking().Where(s => s.SentinelId == sentinel.Id)
                .OrderBy(s => s.Kind).ToArrayAsync(ct);
            var token = Guid.NewGuid();
            sentinel.LeaseToken = token;
            sentinel.LeaseUntil = now + (rows.Any(row => row.Kind == InitiativeSource.SourceKind) ? InitiativeLease : Lease);
            return new(sentinel.Id, token, sentinel.Objective, sentinel.IsGeneral, poll, flush, rows, pending);
        }, ct);

    private async Task<SourceResult> PollAsync(Claim claim, SentinelSourceState state, CancellationToken run, CancellationToken ct)
    {
        if (!sources.TryGetValue(state.Kind, out var source))
            return new(state.Kind, null, [], new(state.Kind, "sentinel_source_missing"));
        var assessed = new List<Result>();
        try
        {
            var batch = source is IContextualSentinelSource contextual
                ? await contextual.ReadAsync(state.Cursor, state.LastSyncedAt, await ReadSourceContextAsync(claim, state.Kind, run), run)
                : await source.ReadAsync(state.Cursor, state.LastSyncedAt, run);
            if (state.Kind == GmailKind && batch.SpamMessageIds is { Count: > 0 } spamIds)
                await MuteNotifiedSendersAsync(spamIds, run);
            if (!batch.Rebaselined)
            {
                foreach (var observation in batch.Observations.DistinctBy(o => o.Id).OrderBy(o => o.ObservedAt))
                {
                    if (await db.SentinelDecisions.AsNoTracking().AnyAsync(d => d.SentinelId == claim.Id &&
                        d.SourceKind == state.Kind && d.ObservationId == observation.Id, run)) continue;
                    // Muted and blocked senders never reach the evaluator; new mail from a blocked sender also leaves the inbox.
                    if (state.Kind == GmailKind && GmailSenderAddress.Parse(observation.Sender) is { } sender &&
                        await (senderRules ?? new GmailSenderRuleStore(db)).GetModeAsync(sender, run) is { } mode)
                    {
                        if (mode == Aegis.Domain.GmailSenderRuleModes.Block && !observation.IsStateOnly)
                            await MoveToSpamAsync(observation.Id, run);
                        continue;
                    }
                    if (await HasNoticeAsync(claim.Id, state.Kind, observation.ThreadKey, observation.Id,
                        claim.IsGeneral ? false : null, run))
                    {
                        assessed.Add(new(observation, new("silent", "already_communicated")));
                        continue;
                    }
                    var previous = await PriorAsync(claim, observation.ThreadKey, run);
                    // A fact of another conversation that waits for its next e-mail lets this e-mail be matched as that follow-up.
                    var inBatch = assessed.Where(a => a.Assessment.FactKey is not null && (!claim.IsGeneral ||
                            a.Observation.ThreadKey == observation.ThreadKey || a.Assessment.Reason == SentinelEvaluator.AwaitingFollowUp))
                        .Select(a => new SentinelPrior(a.Observation.ThreadKey, a.Assessment.FactKey, a.Assessment.MaterialKey,
                            a.Assessment.Reason == SentinelEvaluator.AwaitingFollowUp ? "pending" : a.Assessment.Completion,
                            a.Observation.ObservedAt));
                    var now = clock.GetUtcNow();
                    SentinelPrior[] waiting = !claim.IsGeneral ? [] : await db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == claim.Id &&
                            d.ThreadKey != observation.ThreadKey && d.FactKey != null && d.MaterialKey != null &&
                            (d.Reason == SentinelEvaluator.AwaitingFollowUp && d.RecheckAt != null && d.ExpiresAt > now ||
                             d.Reason == FollowUpMissing && d.PendingSummary != null))
                        .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id).Take(MaximumWaitingFacts)
                        .Select(d => new SentinelPrior(d.ThreadKey, d.FactKey, d.MaterialKey, "pending", d.ObservedAt)).ToArrayAsync(run);
                    var history = inBatch.Reverse().Concat(previous).Take(24).Concat(waiting).ToArray();
                    if (!await IsLeaseCurrentAsync(claim, now, run)) return new(state.Kind, null, [], null);
                    try { assessed.Add(await AssessAsync(claim, state.Kind, observation, history, now, run, ct)); }
                    catch (SentinelSourceException error) when (error.Code == "sentinel_invalid_assessment")
                    {
                        assessed.Add(new(observation, new("deferred", "invalid_assessment",
                            RecheckAt: now + Retry, ExpiresAt: now.AddHours(6))));
                    }
                }
            }
            return new(state.Kind, batch, assessed, null);
        }
        catch (SentinelSourceException error)
        { return new(state.Kind, null, assessed, new(state.Kind, SafeCode(error.Code), error.Authentication)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return new(state.Kind, null, assessed, new(state.Kind, "sentinel_evaluation_unavailable")); }
    }

    private const string GmailKind = "gmail";

    // A spam mark, by Aegis or by the owner in Gmail, on a message that was notified mutes its sender.
    private async Task MuteNotifiedSendersAsync(IReadOnlyList<string> messageIds, CancellationToken ct)
    {
        var rules = senderRules ?? new GmailSenderRuleStore(db);
        var senders = new HashSet<string>();
        foreach (var messageId in messageIds)
            foreach (var decision in await db.GetNotifiedGmailDecisionsAsync(messageId, ct))
                if (decision.SenderAddress is { } sender) senders.Add(sender);
        if (senders.Count == 0) return;
        foreach (var sender in senders) await rules.MuteAsync(sender, ct);
        // Saved here: a poll with no new observations would otherwise leave the mute uncommitted.
        await db.SaveChangesAsync(ct);
        log?.LogInformation("Muted {Count} Gmail senders after spam marks", senders.Count);
    }

    private async Task MoveToSpamAsync(string observationId, CancellationToken ct)
    {
        if (email is null) return;
        // Observation ids end with the Gmail message id.
        var messageId = observationId[(observationId.LastIndexOf(':') + 1)..];
        try
        {
            await email.MarkSpamAsync([messageId], ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            // The message stays unnotified either way; only its location is at risk.
            log?.LogWarning("Could not move a blocked sender's message to spam: {Error}", error.GetType().Name);
        }
    }

    private async Task<RecheckResult> RecheckAsync(Claim claim, SentinelDecision previous, CancellationToken run, CancellationToken ct)
    {
        if (previous.ExpiresAt <= clock.GetUtcNow()) return new(null, "recheck_expired", false);
        if (!claim.Sources.Any(s => s.Kind == previous.SourceKind) ||
            !sources.TryGetValue(previous.SourceKind, out var source) || previous.RecheckEvidence is null)
            return new(null, "source_removed", false);
        try
        {
            var prior = JsonSerializer.Deserialize<SentinelObservation>(previous.RecheckEvidence);
            if (prior is null) return new(null, "missing_evidence", false);
            if (!await IsLeaseCurrentAsync(claim, clock.GetUtcNow(), run)) return new(null, null, false);
            var fresh = await source.RecheckAsync(prior, run);
            if (fresh is null) return new(null, "no_current_evidence", false);
            var waiting = previous.Reason == SentinelEvaluator.AwaitingFollowUp;
            // A newer e-mail in the same conversation ended the wait. The poll judges that e-mail on its own.
            if (waiting && fresh.Id != (previous.RecheckedObservationId ?? previous.ObservationId))
                return new(null, "resolved_by_follow_up", false);
            var history = await PriorAsync(claim, fresh.ThreadKey, run);
            var now = clock.GetUtcNow();
            if (!await IsLeaseCurrentAsync(claim, now, run)) return new(null, null, false);
            // The source returns the current thread even when nothing new arrived, which is the case that may deserve the notice.
            int? waited = waiting ? (int)(now - previous.DecidedAt).TotalMinutes : null;
            var result = await AssessAsync(claim, previous.SourceKind, fresh, history, now, run, ct, waited);
            var assessment = result.Assessment;
            if (waiting && assessment.Outcome == "notify") assessment = assessment with { Reason = FollowUpMissing };
            if (assessment.Outcome == "deferred")
            {
                var expires = previous.ExpiresAt < assessment.ExpiresAt ? previous.ExpiresAt : assessment.ExpiresAt;
                if (expires <= assessment.RecheckAt) return new(null, "recheck_expired", false);
                assessment = assessment with { ExpiresAt = expires };
            }
            return new(result with { Observation = fresh with { Id = $"recheck:{previous.Id:N}" },
                Assessment = assessment, RecheckedObservationId = fresh.Id }, null, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SentinelSourceException error) when (error.Authentication is not null)
        { return new(null, "recheck_source_unavailable", true, new(previous.SourceKind, SafeCode(error.Code), error.Authentication)); }
        catch { return new(null, "recheck_source_unavailable", true); }
    }

    private Task<bool> IsLeaseCurrentAsync(Claim claim, DateTimeOffset now, CancellationToken ct) =>
        db.Sentinels.AsNoTracking().AnyAsync(s => s.Id == claim.Id &&
            s.LeaseToken == claim.Token && s.LeaseUntil > now && (s.EndsAt == null || s.EndsAt > now), ct);

    private async Task<Result> AssessAsync(Claim claim, string kind, SentinelObservation observation,
        IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken run, CancellationToken ct,
        int? waitedMinutes = null)
    {
        if (kind == WeatherAlertSource.SourceKind)
        {
            // The source already decided the owner's rules; a silent candidate keeps its recorded reason.
            if (observation.SilentReason is { } silent) return new(observation, new("silent", silent));
            if (observation.ConfirmedFact is not { } alert || observation.Text.Length is < 3 or > 400 || observation.Text.Any(char.IsControl))
                return new(observation, new("silent", "unverified_evidence"));
            return new(observation, new("notify", "official_alert", alert.FactKey, alert.MaterialKey, Summary: observation.Text),
                Preview: SentinelNotificationPreview.FromHeadline(observation.Subject, observation.Text));
        }
        if (kind == TechnologyNewsSource.SourceKind)
        {
            if (observation.ConfirmedFact is not { } confirmed || NewsLinks(confirmed).Length == 0 ||
                observation.ObservedAt < now - TechnologyNewsSource.Freshness || observation.ObservedAt > now ||
                observation.Text.Length is < 3 or > 400 || observation.Text.Any(char.IsControl))
                return new(observation, new("silent", "unverified_evidence"));
            return new(observation, new("notify", "independent_sources", confirmed.FactKey, confirmed.MaterialKey,
                Summary: observation.Text), Preview: SentinelNotificationPreview.FromHeadline(observation.Subject, observation.Text));
        }
        if (kind == TaskSource.SourceKind || kind == InitiativeSource.SourceKind)
        {
            // The source validated the owner-facing text and its public links; the notice needs at least one of them.
            if (observation.ConfirmedFact is not { } task || NewsLinks(task).Length == 0 ||
                observation.Text.Length is < 3 or > 400 || observation.Text.Any(char.IsControl))
                return new(observation, new("silent", "unverified_evidence"));
            var reason = kind == TaskSource.SourceKind ? "task_fact" : "initiative_fact";
            return new(observation, new("notify", reason, task.FactKey, task.MaterialKey, Summary: observation.Text),
                Preview: SentinelNotificationPreview.FromSummary(observation.Text));
        }
        if (kind == CalendarChangeSource.SourceKind)
        {
            // The source already chose the change; the preview is written from the model's summary without another model call.
            var calendarAssessment = await evaluator.AssessCalendarAsync(observation, history, now, run, kind);
            if (calendarAssessment is not { Outcome: "notify", Summary: { } calendarSummary }) return new(observation, calendarAssessment);
            return new(observation, calendarAssessment, Preview: SentinelNotificationPreview.FromSummary(calendarSummary));
        }
        var assessment = claim.IsGeneral ? await evaluator.AssessGeneralAsync(observation, history, now, run, waitedMinutes, kind) :
            kind == GitHubNotificationSource.SourceKind ? await evaluator.AssessNotificationAsync(claim.Objective, observation, history, now, run, kind) :
            await evaluator.AssessAsync(claim.Objective, observation, history, now, run, kind);
        if (assessment is not { Outcome: "notify", Summary: { } summary }) return new(observation, assessment);
        // Bills and parcels are not summarized again: no digest and no preview model call.
        if (claim.IsGeneral && kind == "gmail" && !assessment.IsUrgent && assessment.Structured is null) return new(observation, assessment);

        SentinelNotificationPreview? preview = null;
        if (previews is not null && assessment.Structured is null)
        {
            try { preview = await previews.GenerateAsync(summary, run); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        return new(observation, assessment, Preview: preview ?? SentinelNotificationPreview.FromSummary(summary));
    }

    private async Task<SentinelSourceContext> ReadSourceContextAsync(Claim claim, string kind, CancellationToken ct)
    {
        // Weather asks the phone only for red alerts without a final decision; the other kinds do not need the list.
        IReadOnlySet<string>? decided = kind == WeatherAlertSource.SourceKind
            ? (await db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == claim.Id && d.SourceKind == kind)
                .Select(d => d.ObservationId).ToArrayAsync(ct)).ToHashSet()
            : null;
        var sent = db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == claim.Id &&
            d.SourceKind == kind && d.Outcome == "notified" && d.FactKey != null && d.MaterialKey != null);
        // Scheduled tasks use their own limit, and none unless the owner set one in chat. The initiative keeps the news limit.
        var limit = kind == TaskSource.SourceKind
            ? (await db.Sentinels.AsNoTracking().Where(s => s.Id == claim.Id).Select(s => s.MaxNoticesPerDay).SingleAsync(ct)) ?? int.MaxValue
            : TechnologyNewsSource.MaximumDailyNotices;
        var now = clock.GetUtcNow();
        // The initiative counts its notices by the day of their round: saved minutes later, they would still fall in the next daily round's 24 h.
        var countToday = kind == InitiativeSource.SourceKind
            ? await sent.CountAsync(d => d.ObservedAt >= new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero), ct)
            : await sent.CountAsync(d => d.DecidedAt >= now.AddDays(-1), ct);
        // The initiative's routine look is drawn from its interval, so the worker passes it on.
        var interval = kind == InitiativeSource.SourceKind
            ? await db.Sentinels.AsNoTracking().Where(s => s.Id == claim.Id).Select(s => s.IntervalMinutes).SingleAsync(ct) : 1440;
        if (countToday >= limit) return new(claim.Objective, [], 0, decided, interval);
        // Joined facts were told inside another notice: they are known, but they are not counted as notices.
        var known = await db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == claim.Id && d.SourceKind == kind &&
                (d.Outcome == "notified" || d.Outcome == "joined") && d.FactKey != null && d.MaterialKey != null)
            .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id).Take(40)
            .Select(d => new SentinelKnownFact(d.FactKey!, d.MaterialKey!, d.ReferenceUrl, d.ObservedAt)).ToArrayAsync(ct);
        return new(claim.Objective, known, limit - countToday, decided, interval);
    }

    private Task<SentinelPrior[]> PriorAsync(Claim claim, string thread, CancellationToken ct) =>
        db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == claim.Id &&
                (!claim.IsGeneral || d.ThreadKey == thread) && d.FactKey != null && d.MaterialKey != null)
            .OrderByDescending(d => d.ThreadKey == thread).ThenByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id)
            .Select(d => new SentinelPrior(d.ThreadKey, d.FactKey, d.MaterialKey, d.Completion, d.ObservedAt))
            .Take(24).ToArrayAsync(ct);

    private Task CommitAsync(Claim claim, IReadOnlyList<SourceResult> polling, RecheckResult? recheck,
        IReadOnlyList<DigestDraft> drafts, CancellationToken ct) =>
        transactions.Locked(async () =>
        {
            var sentinel = await db.Sentinels.SingleOrDefaultAsync(s => s.Id == claim.Id, ct);
            var now = clock.GetUtcNow();
            if (sentinel is null || !SentinelService.IsRunning(sentinel) || sentinel.EndsAt <= now ||
                sentinel.LeaseToken != claim.Token || sentinel.LeaseUntil <= now)
                return false;
            if (claim.FlushGmailDigest)
            {
                foreach (var items in (await SelectGmailDigestAsync(sentinel.Id, now, track: true, ct)).Chunk(MaximumDigestItems))
                {
                    // A merged text is used only for the exact items it was written for.
                    var ids = items.Select(item => item.Id);
                    await PublishGmailDigestAsync(sentinel, items, drafts.FirstOrDefault(draft => draft.Ids.SequenceEqual(ids))?.Lines, now, ct);
                }
            }
            var newDecisions = new List<SentinelDecision>();
            var news = new List<NewsNotice>();
            foreach (var result in polling)
            {
                foreach (var observation in result.Results)
                    newDecisions.Add(await SaveDecisionAsync(sentinel, result.Kind, observation, newDecisions, news, now, ct));
                if (result.Batch?.Round is { } round) await RecordRoundAsync(sentinel.Id, result.Kind, round, now, ct);
                if (result.Batch?.Incident is { } incident) await RecordIncidentAsync(sentinel, result.Kind, incident, now, ct);
                if (result.Batch is not { } batch) continue;
                var source = await db.SentinelSourceStates.SingleAsync(s => s.SentinelId == claim.Id && s.Kind == result.Kind, ct);
                source.Cursor = batch.Cursor;
                if (!batch.HasMore) source.LastSyncedAt = now;
                if (batch.HasMore) sentinel.NextRunAt = Min(sentinel.NextRunAt, now);
                if (batch.RecheckAt is { } recheck) sentinel.NextRunAt = Min(sentinel.NextRunAt, recheck);
                if (batch.Rebaselined)
                {
                    var id = $"baseline:{Digest(batch.Cursor)}";
                    if (!await db.SentinelDecisions.AnyAsync(d => d.SentinelId == claim.Id && d.SourceKind == result.Kind && d.ObservationId == id, ct))
                        db.SentinelDecisions.Add(new() { Id = Guid.NewGuid(), SentinelId = claim.Id, SourceKind = result.Kind,
                            ObservationId = id, ThreadKey = "sync", ObservedAt = now, DecidedAt = now,
                            Outcome = "silent", Reason = "sync_baseline_restored" });
                }
            }
            if (claim.Recheck is { } previous && recheck is not null)
            {
                var stored = await db.SentinelDecisions.SingleAsync(d => d.Id == previous.Id, ct);
                var expired = stored.ExpiresAt <= now;
                if (recheck.Retry && !expired && stored.ExpiresAt is { } expires)
                {
                    stored.RecheckAt = Min(now + Retry, expires);
                }
                else
                {
                    stored.RecheckAt = null;
                    stored.RecheckEvidence = null;
                    stored.Outcome = "rechecked";
                    stored.Reason = expired ? "recheck_expired" : recheck.Reason ?? "fresh_evidence_checked";
                    if (!expired && recheck.Result is { } fresh)
                        await SaveDecisionAsync(sentinel, stored.SourceKind, fresh, newDecisions, news, now, ct);
                }
            }
            await FlushNewsAsync(sentinel, news, now, ct);
            if (claim.Poll || recheck?.Failure is not null)
            {
                SourceFailure[] failures = recheck?.Failure is { } recheckFailure
                    ? [recheckFailure] : polling.Select(x => x.Failure).OfType<SourceFailure>().ToArray();
                var actionable = failures.Where(failure => failure.Authentication is not null).ToArray();
                var notices = actionable.Length == 0 ? failures.Take(1) : actionable;
                foreach (var failure in notices)
                {
                    if (failure.Kind != TechnologyNewsSource.SourceKind || failure.Authentication is not null)
                        sentinel.NextRunAt = Min(sentinel.NextRunAt, now + Retry);
                    var lastSyncedAt = claim.Sources.FirstOrDefault(source => source.Kind == failure.Kind)?.LastSyncedAt;
                    await RecordSourceFailureAsync(sentinel, failure, lastSyncedAt, now, ct);
                }
                sentinel.LastError = notices.FirstOrDefault()?.Code;
            }
            sentinel.LeaseToken = null;
            sentinel.LeaseUntil = null;
            return true;
        }, ct);

    private async Task RecordSourceFailureAsync(Sentinel sentinel, SourceFailure failure, DateTimeOffset? lastSyncedAt,
        DateTimeOffset now, CancellationToken ct)
    {
        const string authenticationThread = "authentication";
        var reconnectUrl = failure.ReconnectUrl;
        if (sentinel.LastError is not null)
        {
            if (failure.Authentication is null) return;
            var latest = await db.SentinelDecisions.AsNoTracking()
                .Where(d => d.SentinelId == sentinel.Id && d.SourceKind == failure.Kind &&
                    d.ThreadKey == authenticationThread && d.Outcome == "source_incident")
                .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id)
                .Select(d => new { d.DecidedAt, d.ReferenceUrl }).FirstOrDefaultAsync(ct);
            if (latest is not null && (lastSyncedAt is null || latest.DecidedAt >= lastSyncedAt) &&
                (reconnectUrl is null || latest.ReferenceUrl == reconnectUrl)) return;
        }

        var summary = SentinelService.SourceProblem(failure.Kind, failure.Code, failure.Authentication);
        var content = reconnectUrl is null ? summary : $"{summary}\n\n[Reconectar](<{reconnectUrl}>)";
        Guid? message = failure.Kind == TechnologyNewsSource.SourceKind && failure.Authentication is null ? null :
            await NotifyAsync(sentinel, content, SentinelNotificationPreview.FromSummary(summary), now, ct);
        db.SentinelDecisions.Add(new()
        {
            Id = Guid.NewGuid(), SentinelId = sentinel.Id, SourceKind = failure.Kind, ObservationId = $"incident:{Guid.NewGuid():N}",
            ThreadKey = failure.Authentication is null ? "sync" : authenticationThread, ObservedAt = now, DecidedAt = now,
            Outcome = "source_incident", Reason = failure.Code, MessageId = message, ReferenceUrl = reconnectUrl,
        });
    }

    // A source that cannot work tells the owner once in the conversation. The decision row keeps the reason for the history.
    private async Task RecordIncidentAsync(Sentinel sentinel, string kind, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var summary = InitiativeSource.Problem(reason);
        var message = await NotifyAsync(sentinel, summary, SentinelNotificationPreview.FromSummary(summary), now, ct);
        db.SentinelDecisions.Add(new()
        {
            Id = Guid.NewGuid(), SentinelId = sentinel.Id, SourceKind = kind, ObservationId = $"incident:{Guid.NewGuid():N}",
            ThreadKey = "sync", ObservedAt = now, DecidedAt = now, Outcome = "source_incident", Reason = reason, MessageId = message,
        });
    }

    // One row per round outcome. A repeat of the latest outcome only moves its time, so silent rounds do not flood the table.
    private async Task RecordRoundAsync(Guid sentinelId, string kind, string round, DateTimeOffset now, CancellationToken ct)
    {
        var outcome = round is TechnologyNewsSource.StoriesSelected or WeatherAlertSource.AlertsSelected or CalendarChangeSource.ChangesSelected or TaskSource.FactsSelected or InitiativeSource.InitiativeSelected
            ? "round_selected" : "round_silent";
        log?.LogInformation("Sentinel round outcome {Outcome}: {Reason}.", outcome, round);
        var latest = await db.SentinelDecisions.Where(d => d.SentinelId == sentinelId && d.SourceKind == kind &&
                d.ThreadKey == TechnologyNewsSource.RoundThread)
            .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id).FirstOrDefaultAsync(ct);
        if (latest is not null && latest.Outcome == outcome && latest.Reason == round)
        {
            latest.DecidedAt = now;
            return;
        }
        db.SentinelDecisions.Add(new()
        {
            Id = Guid.NewGuid(), SentinelId = sentinelId, SourceKind = kind, ObservationId = $"round:{Guid.NewGuid():N}",
            ThreadKey = TechnologyNewsSource.RoundThread, ObservedAt = now, DecidedAt = now, Outcome = outcome, Reason = round,
        });
    }

    private async Task<SentinelDecision> SaveDecisionAsync(Sentinel sentinel, string source, Result result,
        IReadOnlyList<SentinelDecision> recent, List<NewsNotice> news, DateTimeOffset now, CancellationToken ct)
    {
        var (observation, assessment, _, preview) = result;
        NewsNotice? deferred = null;
        var newsLinks = (source == TechnologyNewsSource.SourceKind || source == WeatherAlertSource.SourceKind || source == TaskSource.SourceKind || source == InitiativeSource.SourceKind) && observation.ConfirmedFact is { } verified
            ? NewsLinks(verified) : [];
        var decision = new SentinelDecision
        {
            Id = Guid.NewGuid(), SentinelId = sentinel.Id, SourceKind = source, ObservationId = observation.Id,
            ThreadKey = observation.ThreadKey, ObservedAt = observation.ObservedAt, DecidedAt = now,
            RecheckedObservationId = result.RecheckedObservationId,
            Outcome = assessment.Outcome, Reason = assessment.Reason, IsRead = observation.IsRead, Completion = assessment.Completion,
            FactKey = assessment.FactKey, MaterialKey = assessment.MaterialKey,
            ReferenceUrl = newsLinks.FirstOrDefault()?.Url ?? SafeLink(source, observation.Url),
            RecheckAt = assessment.RecheckAt, ExpiresAt = assessment.ExpiresAt,
            RecheckEvidence = assessment.RecheckAt is null ? null : JsonSerializer.Serialize(observation with { Text = "" }),
            SenderAddress = source == GmailKind ? GmailSenderAddress.Parse(observation.Sender) : null,
        };
        if (assessment is { Outcome: "notify", FactKey: { } billFact, MaterialKey: { } billMaterial, Summary: { } billSummary } &&
            assessment.Structured is not null)
        {
            // Bills and parcels dedupe across threads: a material notified once never repeats, and a delivered parcel is closed.
            var prior = (await db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == sentinel.Id &&
                d.SourceKind == source && d.FactKey == billFact && d.Outcome == "notified").ToListAsync(ct))
                .Concat(recent.Where(d => d.SourceKind == source && d.FactKey == billFact && d.Outcome == "notified")).ToList();
            if (prior.Any(d => d.MaterialKey == billMaterial)) (decision.Outcome, decision.Reason) = ("silent", "duplicate_material");
            else if (prior.Any(d => d.Completion == "completed")) (decision.Outcome, decision.Reason) = ("silent", "tracking_closed");
            else if (prior.Any(d => d.ObservedAt > observation.ObservedAt)) (decision.Outcome, decision.Reason) = ("silent", "stale_evidence");
            else
            {
                decision.MessageId = await NotifyAsync(sentinel, GmailNoticeContent(billSummary, decision.ReferenceUrl),
                    SentinelNotificationPreview.FromSummary(billSummary), now, ct, speechText: billSummary);
                decision.Outcome = "notified";
            }
        }
        else if (assessment is { Outcome: "notify", FactKey: { } fact, MaterialKey: { } material, Summary: { } summary })
        {
            var last = recent.LastOrDefault(d => d.FactKey == fact && (d.Outcome == "notified" || d.PendingSummary != null) &&
                    (!sentinel.IsGeneral || d.ThreadKey == observation.ThreadKey))
                ?? await db.SentinelDecisions.AsNoTracking().Where(d => d.SentinelId == sentinel.Id &&
                    d.FactKey == fact && (d.Outcome == "notified" || d.PendingSummary != null) &&
                    (!sentinel.IsGeneral || d.ThreadKey == observation.ThreadKey))
                    .OrderByDescending(d => d.ObservedAt).ThenByDescending(d => d.DecidedAt).FirstOrDefaultAsync(ct);
            var promotePending = assessment.IsUrgent && last?.PendingSummary is not null;
            if (last is not null && (last.ObservedAt > observation.ObservedAt || (last.MaterialKey == material && !promotePending)))
            {
                decision.Outcome = "silent";
                decision.Reason = last.MaterialKey == material ? "duplicate_material" : "stale_evidence";
            }
            else if (await HasNoticeAsync(sentinel.Id, source, observation.ThreadKey,
                result.RecheckedObservationId ?? observation.Id, !sentinel.IsGeneral, ct))
            {
                decision.Outcome = "silent";
                decision.Reason = "already_communicated";
            }
            else if (source == WeatherAlertSource.SourceKind && await db.SentinelDecisions.AsNoTracking().AnyAsync(d => d.SourceKind == source &&
                    d.FactKey == fact && d.Outcome == "notified" && d.SentinelId != sentinel.Id, ct))
            {
                // Another weather Sentinel of the owner already announced this alert for the same area.
                decision.Outcome = "silent";
                decision.Reason = "duplicate_alert";
            }
            else if (source == TechnologyNewsSource.SourceKind && await NewsLimitReachedAsync(sentinel.Id, recent, now, ct))
            {
                decision.Outcome = "silent";
                decision.Reason = "news_volume_limit";
            }
            else if (sentinel.IsGeneral && source == "gmail" && !assessment.IsUrgent)
            {
                decision.Outcome = "queued";
                decision.PendingSummary = summary;
            }
            else
            {
                var content = newsLinks.Length > 0 ? summary + "\n\n### Fontes\n\n" +
                    string.Join('\n', newsLinks.Select(link => $"- [{link.Publisher}](<{link.Url}>)")) :
                    GmailNoticeContent(summary, decision.ReferenceUrl,
                        source == GitHubNotificationSource.SourceKind ? "Abrir no GitHub" : "Abrir no Gmail");
                decision.Outcome = "notified";
                // Stories of one round share a single notice, sent by FlushNewsAsync once the round is saved.
                if (source == TechnologyNewsSource.SourceKind)
                    deferred = new(decision, content, summary, preview ?? SentinelNotificationPreview.FromSummary(summary), []);
                else
                    // The link label stays out of the speech.
                    decision.MessageId = await NotifyAsync(sentinel, content, preview ?? SentinelNotificationPreview.FromSummary(summary), now, ct,
                        speechText: summary);
            }
        }
        if (sentinel.IsGeneral && decision.FactKey is { } followed)
        {
            // A later e-mail of another conversation that continues a waiting fact ends that wait: no recheck, no notice.
            // The same holds for the notice already queued because the follow-up had not come.
            Expression<Func<SentinelDecision, bool>> waits = d => d.SentinelId == decision.SentinelId && d.FactKey == followed &&
                (d.Reason == SentinelEvaluator.AwaitingFollowUp && d.RecheckAt != null ||
                 d.Reason == FollowUpMissing && d.PendingSummary != null) &&
                d.ThreadKey != decision.ThreadKey && d.ObservedAt <= decision.ObservedAt;
            foreach (var wait in (await db.SentinelDecisions.Where(waits).ToListAsync(ct)).Concat(recent.Where(waits.Compile())))
            {
                wait.Outcome = wait.PendingSummary is null ? "rechecked" : "superseded";
                wait.RecheckAt = null;
                wait.RecheckEvidence = null;
                wait.PendingSummary = null;
                wait.Reason = "resolved_by_follow_up";
            }
        }
        db.SentinelDecisions.Add(decision);
        if (deferred is not null) news.Add(deferred);
        if (decision.Outcome == "notified" && observation.JoinedFacts is { } joined)
        {
            foreach (var fact in joined)
            {
                var row = new SentinelDecision
                {
                    Id = Guid.NewGuid(), SentinelId = sentinel.Id, SourceKind = source, ObservationId = observation.Id + ":" + fact.FactKey,
                    ThreadKey = observation.ThreadKey, ObservedAt = observation.ObservedAt, DecidedAt = now, Outcome = "joined",
                    Reason = "joined_notice", Completion = assessment.Completion, MessageId = decision.MessageId,
                    FactKey = fact.FactKey, MaterialKey = fact.MaterialKey, ReferenceUrl = fact.Links.FirstOrDefault()?.Url,
                };
                db.SentinelDecisions.Add(row);
                deferred?.Told.Add(row);
            }
        }
        return decision;
    }

    // One notice per round: a single story keeps its own notice; two or more are told as paragraphs in selection order.
    private async Task FlushNewsAsync(Sentinel sentinel, List<NewsNotice> news, DateTimeOffset now, CancellationToken ct)
    {
        if (news.Count == 0) return;
        var content = string.Join("\n\n", news.Select(item => item.Content));
        var speech = string.Join(" ", news.Select(item => item.Summary));
        // The phone preview names every story, not only the first.
        var preview = news.Count == 1 ? news[0].Preview : SentinelNotificationPreview.FromSummary(speech);
        var messageId = await NotifyAsync(sentinel, content, preview, now, ct, speechText: speech);
        foreach (var item in news)
        {
            item.Decision.MessageId = messageId;
            foreach (var row in item.Told) row.MessageId = messageId;
        }
    }

    // Untracked, this only previews the items for the digest text: its changes to the other items are discarded.
    private async Task<List<SentinelDecision>> SelectGmailDigestAsync(Guid sentinelId, DateTimeOffset now, bool track, CancellationToken ct)
    {
        var ready = (track ? db.SentinelDecisions : db.SentinelDecisions.AsNoTracking())
            .Where(d => d.SentinelId == sentinelId && d.PendingSummary != null);
        var first = await ready.MinAsync(d => (DateTimeOffset?)d.DecidedAt, ct);
        var deliver = new List<SentinelDecision>();
        if (first is null || first + GmailDigestWindow > now) return deliver;

        var windowEnd = first.Value + GmailDigestWindow;
        var pending = await ready.Where(d => d.DecidedAt < windowEnd)
            .OrderBy(d => d.DecidedAt).ThenBy(d => d.ObservedAt).ThenBy(d => d.Id).ToListAsync(ct);
        foreach (var fact in pending.GroupBy(item => (item.SourceKind, item.ThreadKey, item.FactKey)))
        {
            var item = fact.OrderBy(d => d.ObservedAt).ThenBy(d => d.DecidedAt).ThenBy(d => d.Id).Last();
            foreach (var older in fact.Where(d => d.Id != item.Id))
            {
                older.Outcome = "superseded";
                older.Reason = "newer_notice_in_digest";
                older.PendingSummary = null;
            }

            if (await HasNoticeAsync(sentinelId, item.SourceKind, item.ThreadKey,
                item.RecheckedObservationId ?? item.ObservationId, false, ct))
            {
                item.Outcome = "silent";
                item.Reason = "already_communicated";
                item.PendingSummary = null;
            }
            else if (await db.SentinelDecisions.AnyAsync(d => d.SentinelId == sentinelId &&
                d.SourceKind == item.SourceKind && d.ThreadKey == item.ThreadKey && d.FactKey == item.FactKey &&
                d.Outcome == "notified" && d.DecidedAt >= item.DecidedAt &&
                (d.ObservedAt > item.ObservedAt || (d.ObservedAt == item.ObservedAt && d.MaterialKey == item.MaterialKey)), ct))
            {
                item.Outcome = "superseded";
                item.Reason = "newer_notice_delivered";
                item.PendingSummary = null;
            }
            else deliver.Add(item);
        }

        return deliver;
    }

    private async Task PublishGmailDigestAsync(Sentinel sentinel, SentinelDecision[] items,
        IReadOnlyList<SentinelDigestLine>? lines, DateTimeOffset now, CancellationToken ct)
    {
        // Without a merged text each notice is its own line. Links come from ReferenceUrl, never from the model.
        lines ??= items.Select((item, index) =>
            new SentinelDigestLine([index + 1], item.PendingSummary!, [SentinelDigestWriter.GmailLabel])).ToArray();
        var content = items.Length == 1 ? GmailNoticeContent(items[0].PendingSummary!, items[0].ReferenceUrl) :
            string.Join("\n\n", lines.Select(line =>
            {
                var links = line.Items.Select((number, index) => items[number - 1].ReferenceUrl is { } url
                    ? $"[{(line.Items.Count == 1 ? SentinelDigestWriter.GmailLabel : line.Labels[index])}](<{url}>)" : null)
                    .OfType<string>().ToArray();
                return links.Length == 0 ? line.Text : $"{line.Text}\n{string.Join(" · ", links)}";
            }));
        // Speech and push say what happened: the sentences that fit, never a count. The rest stays in the chat.
        var speech = lines[0].Text;
        foreach (var line in lines.Skip(1))
        {
            if (speech.Length + 1 + line.Text.Length > MaximumSpeechLength) break;
            speech += " " + line.Text;
        }
        var preview = SentinelNotificationPreview.FromHeadline("Gmail", speech);
        var messageId = await NotifyAsync(sentinel, content, preview, now, ct, speech);
        foreach (var item in items)
        {
            item.MessageId = messageId;
            item.Outcome = "notified";
            item.PendingSummary = null;
        }
    }

    private static string GmailNoticeContent(string summary, string? url, string label = "Abrir no Gmail") =>
        url is null ? summary : $"{summary}\n\n[{label}]({url})";

    private async Task<bool> NewsLimitReachedAsync(Guid id, IReadOnlyList<SentinelDecision> inBatch, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.AddDays(-1);
        var published = await db.SentinelDecisions.AsNoTracking().CountAsync(d => d.SentinelId == id &&
            d.SourceKind == TechnologyNewsSource.SourceKind && d.Outcome == "notified" && d.DecidedAt >= cutoff, ct);
        return published + inBatch.Count(d => d.SourceKind == TechnologyNewsSource.SourceKind && d.Outcome == "notified") >=
            TechnologyNewsSource.MaximumDailyNotices;
    }

    private static SentinelEvidenceLink[] NewsLinks(SentinelConfirmedFact fact)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var verified = new List<SentinelEvidenceLink>();
        foreach (var link in fact.Links)
        {
            if (link.Publisher.Length is < 2 or > 60 ||
                !link.Publisher.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '&' or '\'' or '’') ||
                string.IsNullOrWhiteSpace(link.OriginGroup) || !Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.HostNameType != UriHostNameType.Dns || uri.AbsoluteUri.Any(c => c is '<' or '>' or '\r' or '\n')) continue;
            if (!urls.Add(uri.AbsoluteUri)) continue;
            verified.Add(link with { Url = uri.AbsoluteUri });
            if (verified.Count == 4) break;
        }
        return verified.ToArray();
    }

    private Task<bool> HasNoticeAsync(Guid id, string source, string thread, string observationId, bool? otherMode, CancellationToken ct) =>
        db.SentinelDecisions.AsNoTracking().AnyAsync(d => d.SourceKind == source &&
            d.ThreadKey == thread && d.Outcome == "notified" && (d.RecheckedObservationId ?? d.ObservationId) == observationId &&
            (d.SentinelId == id || otherMode != null && db.Sentinels.Any(s => s.Id == d.SentinelId && s.IsGeneral == otherMode)), ct);

    private async Task<Guid> NotifyAsync(Sentinel sentinel, string content, SentinelNotificationPreview preview,
        DateTimeOffset now, CancellationToken ct, string? speechText = null)
    {
        var conversation = await PrimaryConversationService.GetOrCreateLockedAsync(db, ct);
        if (sentinel.IsGeneral || sentinel.Status == SentinelService.NewsActiveStatus)
            sentinel.ConversationId = conversation.Id;
        var message = conversation.AddProactiveMessage(content, now);
        message.AttachAuditData(null, null, null, preview.ToMetadataJson(speechText));
        db.ChatMessages.Add(message);
        db.Set<ProactiveNotification>().Add(new() { ConversationId = conversation.Id, MessageId = message.Id,
            CreatedAt = now, NextAttemptAt = now });
        return message.Id;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string SafeCode(string code) => code.Length <= 64 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
        ? code : "sentinel_source_unavailable";
    private static string? SafeLink(string source, string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && (source == "gmail" && uri.Host == "mail.google.com" ||
            source == GitHubNotificationSource.SourceKind && uri.Host == "github.com") &&
        !uri.AbsoluteUri.Any(c => c is '(' or ')') ? uri.AbsoluteUri : null;
}
