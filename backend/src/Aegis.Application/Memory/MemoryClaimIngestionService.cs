// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Flag-on ingestion (memoria.md seções 3, 4 e 5). Checks are code; meaning is the model's.
public sealed class MemoryClaimIngestionService(IMemoryStore store, IMemoryClaimStore claims, MemorySemanticSearch semantic,
    TimeProvider clock, AegisMetrics metrics, MemoryAutomaticOptions options, IMemoryActivityStore? activity = null)
{
    private static readonly string[] Operations = ["new", "reinforce", "revise", "correct"];
    private static readonly string[] Identities = ["owner", "known", "new", "unsure"];

    // Null when the current message is excluded from every model: the job completes without a model call.
    public async Task<MemoryClaimExtractionInput?> BuildInputAsync(MemoryExtractionSource source, CancellationToken ct)
    {
        if (await claims.IsContextExcludedAsync(source.UserMessageId, ct)) return null;
        var recent = new List<MemoryClaimRecentMessage>();
        foreach (var message in source.Recent)
        {
            if (message.MessageId is not { } id || id == source.UserMessageId) continue;
            if (await claims.IsContextExcludedAsync(id, ct)) continue;
            recent.Add(new(id, message.Role, message.Content));
        }
        // Focus: the people the message names, short names and homonyms included. The owner is never focus: their claims come by relevance.
        var focus = (await MemoryEntityMentions.FindAllAsync(store, source.Target, 5, ct)).Where(x => !x.IsOwner).ToList();
        var owner = await claims.FindOwnerAsync(ct);
        // Fair share per source, every query bounded: people and plans in focus (6), owner text matches (2),
        // owner's open intentions (2), semantic matches (2).
        var people = await claims.ActiveClaimsForEntitiesAsync(focus.Select(x => x.Id).ToArray(), source.ObservedAt, 6, ct);
        var textual = await store.SearchAsync(source.Target, 2, source.ObservedAt, ct);
        IReadOnlyList<MemoryRecord> intentions = owner is null ? Array.Empty<MemoryRecord>()
            : await claims.OpenIntentionsAsync([owner.Id], source.ObservedAt, 2, ct);
        var (ranked, _) = await semantic.SearchDetailedAsync(source.Target, 2, source.ObservedAt, 0.45, ct);
        var records = people.Concat(textual).Concat(intentions).Concat(ranked.Select(x => x.Record)).DistinctBy(x => x.Id).ToArray();
        var claimCandidates = records.Select((record, i) => new MemoryClaimCandidate($"m{i + 1}", record)).ToArray();
        var entityCandidates = new List<MemoryClaimEntityCandidate>();
        // Entities of the offered claims too: a partial or indirect mention still reaches the person already stored.
        var viaClaims = (await store.FindClaimParticipantEntitiesAsync(records.Select(x => x.Id).ToArray(), ct))
            .Select(x => x.EntityId).Where(id => focus.All(f => f.Id != id) && id != owner?.Id).Distinct().ToArray();
        foreach (var id in viaClaims)
            if (await store.FindEntityAsync(id, ct) is { } linked && !linked.IsOwner) focus.Add(linked);
        foreach (var entity in focus.Take(6))
        {
            // Two most recent active claims tell homonyms apart.
            var facts = (await claims.ActiveClaimsForEntitiesAsync([entity.Id], source.ObservedAt, 2, ct))
                .Select(x => x.Content).ToArray();
            entityCandidates.Add(new($"e{entityCandidates.Count + 1}", entity, facts));
        }
        return new(options.OwnerName, source.UserMessageId, source.Target, source.ObservedAt, recent,
            claimCandidates, entityCandidates);
    }

    public async Task<MemoryExtractionSummary> ApplyAsync(MemoryExtractionSource source, MemoryClaimExtractionInput input,
        MemoryClaimExtractionOutput output, CancellationToken ct)
    {
        // Not every provider enforces the bound in the schema: the extra claims are dropped and counted, the first ones stay.
        var excess = output.Claims.Count - MemoryAutomaticOptions.MaxClaims;
        if (excess > 0) output = output with { Claims = output.Claims.Take(MemoryAutomaticOptions.MaxClaims).ToArray() };
        var counters = new int[7];
        var skipReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        void Skip(string reason, int count = 1)
        {
            counters[6] += count;
            skipReasons[reason] = skipReasons.GetValueOrDefault(reason) + count;
            metrics.MemoryAutoSkipped.Add(count);
        }
        if (excess > 0) Skip("claims_over_limit", excess);
        var now = clock.GetUtcNow();
        // The same new person named by several claims of one message is one entity.
        var createdInBatch = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var proposal in output.Claims)
        {
            counters[0]++;
            var (plan, reason) = PlanClaim(input, proposal, now);
            if (plan is null) { Skip(reason!); continue; }
            try
            {
                var outcome = await store.WriteAsync(s => WriteClaimAsync(s, source, plan, createdInBatch, now, ct), ct);
                // Only after the commit: a rolled-back claim must not leave a phantom entity to reuse.
                foreach (var (key, id) in outcome.NewEntities ?? []) createdInBatch[key] = id;
                if (outcome.Action == "skip") { Skip(outcome.Skip ?? "candidate_conflict"); continue; }
                foreach (var extra in outcome.Extras ?? []) Skip(extra);
                counters[5] += outcome.Graph;
                counters[4] += outcome.Closed;
                switch (outcome.Action)
                {
                    case "create": counters[1]++; metrics.MemoryAutoCreated.Add(1); break;
                    case "reinforce": counters[2]++; metrics.MemoryAutoReinforced.Add(1); break;
                    case "correct": counters[3]++; metrics.MemoryAutoCorrected.Add(1); break;
                    case "transition": counters[4]++; metrics.MemoryAutoTransitioned.Add(1); break;
                }
            }
            catch (Exception e) when (e is MemoryException or ArgumentException or InvalidOperationException or KeyNotFoundException)
            { Skip(e is MemoryException memory ? memory.Code : "candidate_conflict"); }
        }
        metrics.MemoryExtractionCandidates.Record(counters[0]);
        return new(counters[0], counters[1], counters[2], counters[3], counters[4], counters[5], counters[6], skipReasons);
    }

    // Explicit memory_remember with the flag on: the owner's own statement as a claim, with no model call.
    public async Task<(MemoryRecord Record, bool Deduplicated)> RememberExplicitAsync(string content, DateTimeOffset? validFrom,
        DateTimeOffset? validUntil, ToolExecutionContext context, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var text = MemoryText.Clean(content, MemoryText.MaxContentLength);
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated,
            null, null, null, null, MemoryTimePrecision.Unknown);
        var result = await store.WriteAsync(async s =>
        {
            var owner = await OwnerAsync(s, now, ct);
            var keys = owner is null ? Array.Empty<MemoryClaimParticipantKey>() : new[] { new MemoryClaimParticipantKey(owner.Id, "declarant", null) };
            var existing = await claims.FindActiveByClaimIdentityAsync(MemoryClaimIdentity.Hash(text, keys, attributes), ct);
            if (existing is not null)
            {
                // The same text with another period is a change of period, not a repeat.
                if ((validFrom is not null || validUntil is not null) &&
                    ((validFrom ?? existing.ValidFrom) != existing.ValidFrom || (validUntil ?? existing.ValidUntil) != existing.ValidUntil))
                {
                    var revised = await claims.ReviseAsync(existing.Id, MemorySupersessionKind.Revision, null,
                        validFrom ?? existing.ValidFrom, validUntil ?? existing.ValidUntil, now, ct);
                    if (!await s.HasEvidenceAsync(revised.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                        s.Add(new MemoryEvidence(revised.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
                    return (revised, false);
                }
                if (!await s.HasEvidenceAsync(existing.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                    s.Add(new MemoryEvidence(existing.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
                return (existing, true);
            }
            var claim = new MemoryRecord(text, validFrom, validUntil, now, attributes);
            // The people it names are tied as probable, so "forget" and "do not bring up" reach this memory too.
            var participants = MemoryClaimRetriever.UnambiguousMentions(await s.ListEntityNamesAsync(ct), text).Where(x => x.Id != owner?.Id)
                .Select(x => new MemoryParticipant(claim.Id, x.Id, "citado", x.CanonicalName, null, null, MemoryParticipantLink.Probable, now)).ToList();
            if (owner is not null) participants.Insert(0, new(claim.Id, owner.Id, "declarant", null, null, null, MemoryParticipantLink.Resolved, now));
            await claims.CreateClaimAsync(claim, participants, now, ct);
            s.Add(new MemoryEvidence(claim.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
            await s.ObserveAsync(context.ConversationId, [claim], "memory_remember", now, ct);
            if (activity is not null)
                await activity.RecordAsync(new(context.ConversationId, context.UserMessageId, MemoryActivityKind.Created,
                    MemoryActivitySource.ExplicitTool, MemoryActivityTargetType.MemoryRecord, claim.Id, now), ct);
            return (claim, false);
        }, ct);
        if (result.Item2) metrics.MemoryDeduplicated.Add(1); else { metrics.MemoryCreated.Add(1); metrics.MemoryProjectionJobsCreated.Add(1); }
        return result;
    }

    // Quote check: spaces, case and punctuation variants only. Accents and words are compared exactly.
    internal static bool QuoteFound(string haystack, string? quote)
    {
        var needle = Fold(quote);
        return needle.Length > 0 && (" " + Fold(haystack) + " ").Contains(" " + needle + " ", StringComparison.Ordinal);
    }

    private static string Fold(string? value) =>
        string.Join(' ', new string((value ?? "").Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    // A relation the graph cannot hold (after dropping accents) loses only the label, never the claim.
    private static string SafePredicate(string? relation)
    {
        try
        {
            var plain = new string((relation ?? "").Normalize(System.Text.NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
            return MemoryText.NormalizePredicate(plain);
        }
        catch (ArgumentException) { return ""; }
    }

    private static bool Closes(MemoryClaimEffect effect) =>
        effect is MemoryClaimEffect.Realizes or MemoryClaimEffect.RealizesOtherWay or MemoryClaimEffect.Replaces or MemoryClaimEffect.Abandons;

    // Checks that need no database. A drop returns its counted reason.
    private static (Plan? Plan, string? Reason) PlanClaim(MemoryClaimExtractionInput input, MemoryClaimProposal p, DateTimeOffset now)
    {
        var text = MemoryText.Clean(p.Text ?? "", MemoryText.MaxContentLength);
        // The model's lists may come back null when a field is omitted.
        var participantsIn = p.Participants ?? [];
        if (text.Length == 0 || !Operations.Contains(p.Operation) ||
            !Enum.TryParse<MemoryMode>(p.Mode, true, out var mode) || !Enum.TryParse<MemoryCertainty>(p.Certainty, true, out var certainty) ||
            !Enum.TryParse<MemoryBasis>(p.Basis, true, out var basis) || participantsIn.Count is 0 or > 10 ||
            participantsIn.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() != participantsIn.Count ||
            participantsIn.Any(x => string.IsNullOrWhiteSpace(x.Role) || !Identities.Contains(x.Identity)))
            return (null, "invalid_structure");
        if (!QuoteFound(input.Current, p.Quote)) return (null, "quote_not_found");
        // Every string that will be stored is checked, not only the claim text and its quote.
        var stored = new[] { text, p.Quote, p.Condition, p.ReportedVia, p.Time?.Text }
            .Concat(participantsIn.SelectMany(x => new[] { x.Quote, x.Mention, x.Name }));
        if (stored.Any(MemorySecretGuard.ContainsSecret)) return (null, "secret");
        if (!TryTime(p.Time, out var from, out var until, out var precision)) return (null, "invalid_structure");
        Guid? targetId = null;
        if (p.Operation is "revise" or "correct")
        {
            targetId = input.Claims.FirstOrDefault(c => c.Ref == p.Target)?.Record.Id;
            if (targetId is null) return (null, "invalid_memory_ref");
        }
        // A reinforcement names the claim it repeats. A target that was not offered is ignored: identity matching decides.
        else if (p.Operation == "reinforce")
            targetId = input.Claims.FirstOrDefault(c => c.Ref == p.Target)?.Record.Id;
        var participants = participantsIn.Select(x => PlanParticipantOf(input, x with { Role = ShortRole(x.Role) }, now)).ToArray();
        var extra = new List<string>();
        var effects = new List<(Guid Target, MemoryClaimEffect Effect)>();
        foreach (var effect in p.Effects ?? [])
        {
            var target = input.Claims.FirstOrDefault(c => c.Ref == effect.Target)?.Record.Id;
            if (target is null) extra.Add("invalid_memory_ref");
            else if (!Enum.TryParse<MemoryClaimEffect>(effect.Effect, true, out var parsed)) extra.Add("invalid_structure");
            else effects.Add((target.Value, parsed));
        }
        return (new Plan(p.Operation, text, mode, certainty, basis, p.ReportedBy,
            string.IsNullOrWhiteSpace(p.ReportedVia) ? null : MemoryText.Clean(p.ReportedVia, 200),
            string.IsNullOrWhiteSpace(p.Condition) ? null : MemoryText.Clean(p.Condition, 400),
            from, until, string.IsNullOrWhiteSpace(p.Time?.Text) ? null : MemoryText.Clean(p.Time!.Text!, 200), precision,
            targetId, participants, p.Label, effects, extra), null);
    }

    private static PlanParticipant PlanParticipantOf(MemoryClaimExtractionInput input, MemoryClaimProposalParticipant x, DateTimeOffset now)
    {
        // Support: the quote must be in the current message or in an earlier message of the owner.
        Guid? support = null;
        if (Guid.TryParse(x.QuoteMessage, out var quoteMessage))
        {
            if (quoteMessage == input.CurrentMessageId && QuoteFound(input.Current, x.Quote)) support = quoteMessage;
            else if (input.Recent.FirstOrDefault(m => m.MessageId == quoteMessage && m.Role == "user") is { } owned &&
                QuoteFound(owned.Content, x.Quote)) support = owned.MessageId;
        }
        var mention = string.IsNullOrWhiteSpace(x.Mention) ? null : MemoryText.Clean(x.Mention, 200);
        if (support is null || string.IsNullOrWhiteSpace(x.Quote))
            return new(x.Key, x.Role, mention, null, null, false, null, null, MemoryParticipantLink.Pending);
        var quote = MemoryText.Clean(x.Quote, MemoryText.MaxContentLength);
        if (x.Identity == "owner") return new(x.Key, x.Role, mention, quote, support, true, null, null, MemoryParticipantLink.Resolved);
        var known = string.IsNullOrWhiteSpace(x.Entity) ? null : input.Entities.FirstOrDefault(e => e.Ref == x.Entity)?.Entity.Id;
        var name = string.IsNullOrWhiteSpace(x.Name) ? x.Mention : x.Name;
        return x.Identity switch
        {
            "known" when known is not null => new(x.Key, x.Role, mention, quote, support, false, known, null, MemoryParticipantLink.Resolved),
            "new" when name is { } n && n.Any(char.IsLetterOrDigit) => new(x.Key, x.Role, mention, quote, support, false, null,
                new MemoryEntity(MemoryText.Clean(name, 200), x.Kind, now), MemoryParticipantLink.Resolved),
            "unsure" when known is not null => new(x.Key, x.Role, mention, quote, support, false, known, null, MemoryParticipantLink.Probable),
            _ => new(x.Key, x.Role, mention, quote, support, false, null, null, MemoryParticipantLink.Pending),
        };
    }

    // The role is a label. A wordy one is shortened, never a reason to lose the fact.
    private static string ShortRole(string role)
    {
        const int max = 40;
        var clean = MemoryText.Clean(role, int.MaxValue);
        if (clean.Length <= max) return clean;
        var cut = clean.LastIndexOf(' ', max);
        return (cut > 0 ? clean[..cut] : clean[..max]).Trim();
    }

    private static bool TryTime(MemoryClaimProposalTime? time, out DateTimeOffset? from, out DateTimeOffset? until, out MemoryTimePrecision precision)
    {
        from = null; until = null; precision = MemoryTimePrecision.Unknown;
        if (time is null) return true;
        if (time.From is not null)
        {
            if (!DateTimeOffset.TryParse(time.From, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            from = parsed;
        }
        if (time.Until is not null)
        {
            if (!DateTimeOffset.TryParse(time.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            until = parsed;
        }
        // A date without an hour names the whole day: "yesterday" comes as the same day at both ends.
        if (until is not null && time.Until!.Trim().Length == 10) until = until.Value.AddDays(1);
        if (from is not null && until is not null && until <= from) return false;
        return time.Precision is null || Enum.TryParse(time.Precision, true, out precision);
    }

    // The owner entity is created once, from configuration. Without configuration owner participants stay Pending.
    private async Task<MemoryEntity?> OwnerAsync(IMemoryStore s, DateTimeOffset now, CancellationToken ct)
    {
        var existing = await claims.FindOwnerAsync(ct);
        if (existing is not null || string.IsNullOrWhiteSpace(options.OwnerName)) return existing;
        var name = MemoryText.Clean(options.OwnerName, 200);
        // An entity already carrying this name (for example the personal hub) becomes the owner; a second one is never created.
        var same = (await s.ListEntityNamesAsync(ct)).Where(x => x.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)).Select(x => x.Entity.Id).Distinct().ToList();
        if (same.Count == 1 && await s.FindEntityAsync(same[0], ct) is { } adopted)
        {
            adopted.MarkOwner(now);
            return adopted;
        }
        var owner = new MemoryEntity(name, null, now);
        owner.MarkOwner(now);
        s.Add(owner);
        s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity, owner.Id, owner.Revision,
            MemoryProjectionOperation.Upsert, now));
        return owner;
    }

    private async Task<Outcome> WriteClaimAsync(IMemoryStore s, MemoryExtractionSource source, Plan plan,
        Dictionary<string, Guid> createdInBatch, DateTimeOffset now, CancellationToken ct)
    {
        if (!await s.SourceIsAvailableAsync(source, ct)) return new Outcome("skip", "source_unavailable");
        // The message may have been excluded from memory after the input was built.
        if (await claims.IsContextExcludedAsync(source.UserMessageId, ct)) return new Outcome("skip", "excluded_message");
        // A repeat of an offered claim adds evidence and confirmation to it. Nothing is created and no event is emitted.
        if (plan.Operation == "reinforce" && plan.TargetId is { } repeatedId && await s.FindRecordAsync(repeatedId, ct) is { Status: MemoryStatus.Active } repeated)
        {
            var repeatedEntities = (await s.FindClaimParticipantEntitiesAsync([repeated.Id], ct)).Select(x => x.EntityId).ToArray();
            if (!await claims.MayLearnFromSourceAsync(repeatedEntities, source.ObservedAt, ct)) return new Outcome("skip", "restricted");
            await AddEvidenceAsync(s, repeated.Id, source, now, ct);
            await claims.ConfirmByOwnerAsync(repeated.Id, source.ObservedAt, ct);
            return new Outcome("reinforce");
        }
        var owner = plan.Participants.Any(x => x.Owner) ? await OwnerAsync(s, now, ct) : null;
        // A retry of this message reuses the people its earlier attempt already created.
        var known = new Dictionary<string, Guid>(createdInBatch, StringComparer.Ordinal);
        foreach (var entity in plan.Participants.Select(x => x.NewEntity).OfType<MemoryEntity>().DistinctBy(NewKey))
            if (!known.ContainsKey(NewKey(entity)) && await claims.FindEntityFromMessageAsync(entity.NormalizedName, entity.EntityType, source.UserMessageId, ct) is { } earlier)
                known[NewKey(entity)] = earlier.Id;
        // One id per distinct new person: earlier claims of this message first, then the first one named here.
        var newIds = plan.Participants.Select(x => x.NewEntity).OfType<MemoryEntity>().GroupBy(NewKey)
            .ToDictionary(g => g.Key, g => known.GetValueOrDefault(g.Key, g.First().Id));
        // A "new" person whose name an entity already carries is not duplicated: one match is a probable link, several are left pending.
        var taken = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        foreach (var entity in plan.Participants.Select(x => x.NewEntity).OfType<MemoryEntity>().DistinctBy(NewKey))
        {
            if (known.ContainsKey(NewKey(entity))) continue;
            var holders = (await s.FindCanonicalEntitiesAsync(entity.NormalizedName, ct)).Concat(await s.FindAliasedEntitiesAsync(entity.NormalizedName, ct))
                .Where(e => !e.IsOwner && e.MergedIntoId is null && e.RetiredAt is null).Select(e => e.Id).Distinct().ToArray();
            if (holders.Length > 0) taken[NewKey(entity)] = holders.Length == 1 ? holders[0] : null;
        }
        var bound = plan.Participants.Select(x => x.Owner
                ? new Bound(x, owner?.Id, owner is null ? MemoryParticipantLink.Pending : MemoryParticipantLink.Resolved)
                : x.NewEntity is not null && taken.TryGetValue(NewKey(x.NewEntity), out var holder)
                    ? new Bound(x, holder, holder is null ? MemoryParticipantLink.Pending : MemoryParticipantLink.Probable)
                : x.NewEntity is not null
                    ? new Bound(x, newIds[NewKey(x.NewEntity)], MemoryParticipantLink.Resolved)
                    : new Bound(x, x.EntityId, x.EntityId is null ? MemoryParticipantLink.Pending : x.Link))
            .ToArray();
        var existingIds = bound.Where(x => x.EntityId is not null && x.Participant.NewEntity is null).Select(x => x.EntityId!.Value).ToArray();
        // A new person carrying the name of a restricted one is restricted too: the claim is not learned around the restriction.
        var sameName = new List<Guid>();
        foreach (var entity in plan.Participants.Select(x => x.NewEntity).OfType<MemoryEntity>().DistinctBy(NewKey))
        {
            sameName.AddRange((await s.FindCanonicalEntitiesAsync(entity.NormalizedName, ct)).Select(e => e.Id));
            sameName.AddRange((await s.FindAliasedEntitiesAsync(entity.NormalizedName, ct)).Select(e => e.Id));
        }
        if (!await claims.MayLearnFromSourceAsync(existingIds.Concat(sameName).ToArray(), source.ObservedAt, ct)) return new Outcome("skip", "restricted");
        var newEntities = new List<(string, Guid)>();
        foreach (var entity in bound.Select(x => x.Participant.NewEntity).OfType<MemoryEntity>()
                     .Where(x => !known.ContainsKey(NewKey(x)) && !taken.ContainsKey(NewKey(x))).DistinctBy(NewKey))
        {
            newEntities.Add((NewKey(entity), entity.Id));
            s.Add(entity);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity, entity.Id, entity.Revision,
                MemoryProjectionOperation.Upsert, now));
        }
        var reportedId = bound.FirstOrDefault(x => x.Participant.Key == plan.ReportedKey && x.Link == MemoryParticipantLink.Resolved)?.EntityId;
        var attributes = new MemoryClaimAttributes(plan.Mode, plan.Certainty, plan.Basis, reportedId, plan.ReportedVia,
            plan.Condition, plan.TimeText, plan.Precision);
        var keys = bound.Select(x => new MemoryClaimParticipantKey(x.EntityId, x.Participant.Role,
            x.Participant.Mention is null ? null : MemoryText.Normalize(x.Participant.Mention, 200))).ToArray();
        var hash = MemoryClaimIdentity.Hash(plan.Text, keys, attributes);

        MemoryRecord claim;
        var action = "create";
        if (plan.Operation is "new" or "reinforce" && await claims.FindActiveByClaimIdentityAsync(hash, ct) is { } same)
        {
            // The owner said it again: only the confirmation moves; no activity event.
            await claims.ConfirmByOwnerAsync(same.Id, source.ObservedAt, ct);
            claim = same;
            action = "reinforce";
        }
        else if (plan.Operation is "revise" or "correct")
        {
            var target = await s.FindRecordAsync(plan.TargetId!.Value, ct);
            if (target is null || target.Status != MemoryStatus.Active) return new Outcome("skip", "stale_target");
            // A late message may add evidence to a claim the owner stated later, but never supersede it.
            if (await claims.LatestStatementAsync(target.Id, ct) is { } latest && latest > source.ObservedAt)
            {
                await AddEvidenceAsync(s, target.Id, source, now, ct);
                return new Outcome("reinforce");
            }
            claim = await claims.ReviseAsync(target.Id, plan.Operation == "correct" ? MemorySupersessionKind.Correction : MemorySupersessionKind.Revision,
                plan.Text, plan.From, plan.Until, now, ct, attributes, Rows(bound, Guid.Empty, now));
            action = plan.Operation == "correct" ? "correct" : "transition";
        }
        else
        {
            claim = new MemoryRecord(plan.Text, plan.From, plan.Until, now, attributes);
            await claims.CreateClaimAsync(claim, Rows(bound, claim.Id, now), now, ct);
        }
        // The fact is as recent as the message that told it, not as the moment it was processed (an imported or late message).
        if (action != "reinforce") await claims.ConfirmByOwnerAsync(claim.Id, source.ObservedAt, ct);
        await AddEvidenceAsync(s, claim.Id, source, now, ct);
        if (action != "reinforce" && activity is not null)
            await activity.RecordAsync(new(source.ConversationId, source.UserMessageId,
                action == "create" ? MemoryActivityKind.Created : MemoryActivityKind.Updated,
                MemoryActivitySource.AutomaticExtraction, MemoryActivityTargetType.MemoryRecord, claim.Id, now), ct);
        var extra = new List<string>(plan.Extra);
        var graph = 0;
        if (plan.Label is { } label && plan.Mode == MemoryMode.Actual && plan.Certainty == MemoryCertainty.Firm && plan.Basis == MemoryBasis.Stated)
        {
            var from = bound.FirstOrDefault(x => x.Participant.Key == label.From);
            var to = bound.FirstOrDefault(x => x.Participant.Key == label.To);
            var predicate = SafePredicate(label.Relation);
            if (from?.Link != MemoryParticipantLink.Resolved || to?.Link != MemoryParticipantLink.Resolved || from.EntityId == to.EntityId || predicate.Length == 0)
                extra.Add("relation_invalid");
            else if (await claims.AddRelationAsync(from.EntityId!.Value, predicate, to.EntityId!.Value, claim.ValidFrom, claim.ValidUntil, claim.Id, now, ct))
                graph++;
        }
        var closed = 0;
        foreach (var (targetId, effect) in plan.Effects)
        {
            var target = await s.FindRecordAsync(targetId, ct);
            if (target is null || target.Status != MemoryStatus.Active || target.Id == claim.Id) { extra.Add("stale_target"); continue; }
            // Only something that happened, said without doubt, realizes a plan: a new plan or a guess leaves it open and unlinked.
            if (effect is MemoryClaimEffect.Realizes or MemoryClaimEffect.RealizesOtherWay && (plan.Mode != MemoryMode.Actual || plan.Certainty != MemoryCertainty.Firm))
            { extra.Add("effect_unsupported"); continue; }
            await claims.AddEffectAsync(claim.Id, targetId, effect, now, ct);
            // A closing effect ends an intention as a new version, whether its start is past or still ahead.
            if (!Closes(effect) || target.Mode != MemoryMode.Intended) continue;
            // An older message does not end an intention that a later statement has already moved on.
            if (await claims.LatestStatementAsync(target.Id, ct) is { } latestTarget && latestTarget > source.ObservedAt) continue;
            // A future start cannot stay as a period ending before it begins: the intention ends now without one.
            var from = target.ValidFrom is { } start && start < source.ObservedAt ? start : (DateTimeOffset?)null;
            var next = await claims.ReviseAsync(target.Id, MemorySupersessionKind.Revision, null, from, source.ObservedAt, now, ct);
            await claims.ConfirmByOwnerAsync(next.Id, source.ObservedAt, ct);
            closed++;
            if (activity is not null)
                await activity.RecordAsync(new(source.ConversationId, source.UserMessageId, MemoryActivityKind.Updated,
                    MemoryActivitySource.AutomaticExtraction, MemoryActivityTargetType.MemoryRecord, next.Id, now), ct);
        }
        foreach (var participant in bound.Where(x => x.Link == MemoryParticipantLink.Resolved && x.Participant.Mention is not null))
        {
            // A name or alias links pending mentions anywhere. A contextual reference (pronoun, role) links inside its own conversation.
            var mention = MemoryText.Normalize(participant.Participant.Mention!, 200);
            var namesEntity = await NamesEntityAsync(s, participant, mention, ct);
            await claims.LinkPendingMentionAsync(mention, participant.EntityId!.Value, namesEntity ? null : (Guid?)source.ConversationId, now, ct);
        }
        return new Outcome(action, Extras: extra, Graph: graph, Closed: closed, NewEntities: newEntities);
    }


    private static async Task AddEvidenceAsync(IMemoryStore s, Guid claimId, MemoryExtractionSource source, DateTimeOffset now, CancellationToken ct)
    {
        if (!await s.HasEvidenceAsync(claimId, MemorySourceKind.UserStatement, source.UserMessageId, ct))
            s.Add(new MemoryEvidence(claimId, MemorySourceKind.UserStatement, source.ConversationId, source.UserMessageId, source.ObservedAt, now));
    }

    // The mention is the entity's own name or one of its aliases: judged on stored names, not on words.
    private static async Task<bool> NamesEntityAsync(IMemoryStore s, Bound participant, string mention, CancellationToken ct)
    {
        if (participant.Participant.NewEntity is { } created) return created.NormalizedName == mention;
        if (participant.EntityId is not { } id) return false;
        if (await s.FindEntityAsync(id, ct) is { } entity && entity.NormalizedName == mention) return true;
        return await s.FindAliasAsync(id, mention, ct) is not null;
    }

    private static MemoryParticipant[] Rows(IEnumerable<Bound> bound, Guid claimId, DateTimeOffset now) =>
        bound.Select(x => new MemoryParticipant(claimId, x.EntityId, x.Participant.Role, x.Participant.Mention, x.Participant.Quote,
            x.Participant.SupportMessageId, x.Link, now)).ToArray();

    // The kind is free text from the model: one name in one message is one entity, whatever kind it was given.
    private static string NewKey(MemoryEntity e) => e.NormalizedName;
    private sealed record Bound(PlanParticipant Participant, Guid? EntityId, MemoryParticipantLink Link);

    private sealed record Plan(string Operation, string Text, MemoryMode Mode, MemoryCertainty Certainty, MemoryBasis Basis,
        string? ReportedKey, string? ReportedVia, string? Condition, DateTimeOffset? From, DateTimeOffset? Until, string? TimeText,
        MemoryTimePrecision Precision, Guid? TargetId, IReadOnlyList<PlanParticipant> Participants,
        MemoryClaimProposalLabel? Label, IReadOnlyList<(Guid Target, MemoryClaimEffect Effect)> Effects, IReadOnlyList<string> Extra);

    private sealed record PlanParticipant(string Key, string Role, string? Mention, string? Quote, Guid? SupportMessageId,
        bool Owner, Guid? EntityId, MemoryEntity? NewEntity, MemoryParticipantLink Link);

    private sealed record Outcome(string Action, string? Skip = null, List<string>? Extras = null, int Graph = 0, int Closed = 0,
        List<(string Key, Guid Id)>? NewEntities = null);
}
