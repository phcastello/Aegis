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
        var owner = await claims.FindOwnerAsync(ct);
        var names = await NamesAsync(store, ct);
        // Who the conversation is about, surest first: named now, tied to the recent messages by earlier claims, named in them, and
        // everyone who could be meant by part of a name. The owner is never a candidate: their claims come by relevance.
        var said = MemoryNameIndex.Words(source.Target);
        var heard = recent.AsEnumerable().Reverse().Select(x => (Message: x, Words: MemoryNameIndex.Words(x.Content))).ToArray();
        var taught = await claims.MessageEntitiesAsync(recent.Select(x => x.MessageId).ToArray(), ct);
        var focusIds = names.Whole(said).SelectMany(x => x.Entities)
            .Concat(names.Parts(said).SelectMany(x => x.Entities))
            .Concat(heard.SelectMany(x => taught.Where(t => t.MessageId == x.Message.MessageId).Select(t => t.EntityId)))
            .Concat(heard.SelectMany(x => names.Whole(x.Words).SelectMany(m => m.Entities)))
            .Concat(heard.Where(x => x.Message.Role == "user").SelectMany(x => names.Parts(x.Words).SelectMany(m => m.Entities)))
            .Where(names.Entities.ContainsKey).Distinct().Where(id => !names.Entities[id].IsOwner).Take(MaxEntities).ToList();
        // Fair share per source, every query bounded: people and plans in focus (6), what this conversation already taught (4),
        // owner text matches (2), owner's open intentions (2), semantic matches (2).
        var people = await claims.ActiveClaimsForEntitiesAsync(names.Whole(said).SelectMany(x => x.Entities).Where(focusIds.Contains).Distinct().ToArray(), source.ObservedAt, 6, ct);
        var conversation = await claims.ConversationClaimsAsync(source.ConversationId, source.ObservedAt, 4, ct);
        var textual = await store.SearchAsync(source.Target, 2, source.ObservedAt, ct);
        IReadOnlyList<MemoryRecord> intentions = owner is null ? Array.Empty<MemoryRecord>()
            : await claims.OpenIntentionsAsync([owner.Id], source.ObservedAt, 2, ct);
        var (ranked, _) = await semantic.SearchDetailedAsync(source.Target, 2, source.ObservedAt, 0.45, ct);
        var records = people.Concat(conversation).Concat(textual).Concat(intentions).Concat(ranked.Select(x => x.Record)).DistinctBy(x => x.Id).ToArray();
        var claimCandidates = records.Select((record, i) => new MemoryClaimCandidate($"m{i + 1}", record)).ToArray();
        // Entities of the offered claims too: an indirect mention ("my cat") still reaches the one already stored.
        var present = focusIds.ToHashSet();
        foreach (var (_, id) in await store.FindClaimParticipantEntitiesAsync(records.Select(x => x.Id).ToArray(), ct))
            if (names.Entities.TryGetValue(id, out var linked) && !linked.IsOwner && !focusIds.Contains(id) && focusIds.Count < MaxEntities) focusIds.Add(id);
        // What says who someone is tells people apart; the newest facts often do not.
        var defining = await store.FindRelationClaimIdsAsync(focusIds, ct);
        var entityCandidates = new List<MemoryClaimEntityCandidate>();
        foreach (var id in focusIds)
        {
            var own = await claims.ActiveClaimsForEntitiesAsync([id], source.ObservedAt, 100, ct);
            var facts = own.Where(x => defining.Contains(x.Id)).Take(2).Concat(own.Take(1)).Concat(own.Take(2)).DistinctBy(x => x.Id).Take(3)
                .Select(x => x.Content.Length > 240 ? x.Content[..240] + "…" : x.Content).ToArray();
            var entity = names.Entities[id];
            entityCandidates.Add(new($"e{entityCandidates.Count + 1}", entity, facts,
                names.NamesOf(id).Where(x => !x.Equals(entity.CanonicalName, StringComparison.OrdinalIgnoreCase)).ToArray(), present.Contains(id)));
        }
        var refs = entityCandidates.ToDictionary(x => x.Entity.Id, x => x.Ref);
        var about = recent.Select(x => x with
        {
            About = taught.Where(t => t.MessageId == x.MessageId).Select(t => t.EntityId).Concat(names.Whole(MemoryNameIndex.Words(x.Content)).SelectMany(m => m.Entities))
                .Distinct().Where(refs.ContainsKey).Select(id => refs[id]).ToArray()
        }).ToArray();
        var later = new List<MemoryClaimRecentMessage>();
        foreach (var message in source.Later ?? [])
            if (message.MessageId is { } id && !await claims.IsContextExcludedAsync(id, ct)) later.Add(new(id, message.Role, message.Content));
        return new(options.OwnerName, source.UserMessageId, source.Target, source.ObservedAt, about, claimCandidates, entityCandidates, later);
    }

    // Enough for two circles of people at once; the facts of each are what costs.
    private const int MaxEntities = 12;
    private const int MaxReferences = 12;

    // Merged entities answer by the one they were merged into.
    private static async Task<MemoryNameIndex> NamesAsync(IMemoryStore s, CancellationToken ct)
    {
        var listed = await s.ListEntityNamesAsync(ct);
        var byId = listed.Select(x => x.Entity).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        MemoryEntity Canonical(MemoryEntity entity)
        {
            for (var steps = 0; steps < 10 && entity.MergedIntoId is { } next && byId.TryGetValue(next, out var target); steps++) entity = target;
            return entity;
        }
        return new(listed.Select(x => (Canonical(x.Entity), x.Name)).ToArray());
    }

    // The quote proves what was said, not who it was about. Whoever is not said by a name of their own gets a second reading,
    // unless the conversation holds a single candidate of that kind.
    public async Task<MemoryReferenceReview> ReviewAsync(IMemoryClaimExtractionClient client, MemoryClaimExtractionInput input,
        MemoryClaimExtractionOutput output, CancellationToken ct)
    {
        var names = await NamesAsync(store, ct);
        var references = new Dictionary<string, MemoryClaimReference>(StringComparer.Ordinal);
        var keys = new Dictionary<(int, string), string>();
        for (var i = 0; i < Math.Min(output.Claims.Count, MemoryAutomaticOptions.MaxClaims); i++)
            foreach (var x in output.Claims[i].Participants ?? [])
            {
                if (string.IsNullOrWhiteSpace(x.Mention) || !NeedsReading(input, names, x)) continue;
                var same = MemoryText.Normalize(x.Mention, 200) + "\n" + Fold(x.Quote);
                if (!references.ContainsKey(same))
                {
                    if (references.Count == MaxReferences) continue;
                    references[same] = new($"p{references.Count + 1}", MemoryText.Clean(x.Mention, 200), x.Quote);
                }
                keys[(i, x.Key)] = references[same].Key;
            }
        if (references.Count == 0) return new(keys, new Dictionary<string, MemoryReferenceVerdict>());
        IReadOnlyList<MemoryReferenceVerdict> verdicts;
        try { verdicts = await client.ReadReferencesAsync(input, references.Values.ToArray(), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        // Without the second reading the claim is still learned, with the doubt written in it.
        catch (Exception) { verdicts = []; }
        var byKey = verdicts.GroupBy(x => x.Key).ToDictionary(x => x.Key, x => x.First());
        return new(keys, references.Values.ToDictionary(x => x.Key, x => byKey.GetValueOrDefault(x.Key) ?? new(x.Key, "failed", null)));
    }

    private static bool NeedsReading(MemoryClaimExtractionInput input, MemoryNameIndex names, MemoryClaimProposalParticipant x)
    {
        if (x.Identity == "owner" || input.Entities.Count == 0) return false;
        var words = MemoryNameIndex.Words(x.Mention);
        if (x.Identity == "new") return names.Whole(words).Count > 0 || names.Parts(words).Count > 0;
        var chosen = input.Entities.FirstOrDefault(e => e.Ref == x.Entity);
        if (chosen is null) return true;
        if (names.Proves(x.Mention, chosen.Entity.Id)) return false;
        return x.Identity != "known" || !chosen.Present ||
            input.Entities.Any(e => e.Present && e.Ref != chosen.Ref && string.Equals(e.Entity.EntityType, chosen.Entity.EntityType, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<MemoryExtractionSummary> ApplyAsync(MemoryExtractionSource source, MemoryClaimExtractionInput input,
        MemoryClaimExtractionOutput output, CancellationToken ct, MemoryReferenceReview? review = null)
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
        var names = await NamesAsync(store, ct);
        var traced = new List<MemoryExtractionTraceClaim>();
        void Trace(int index, string outcome, Outcome? result) => traced.Add(new(result?.ClaimId, outcome, (output.Claims[index].Participants ?? [])
            .Where(x => x.Identity != "owner").Select(x =>
            {
                var bound = result?.People?.FirstOrDefault(p => p.Key == x.Key);
                var verdict = review?.For(index, x.Key);
                return new MemoryExtractionTraceLink(input.Entities.FirstOrDefault(e => e.Ref == x.Entity)?.Entity.Id, x.Identity ?? "", verdict?.Verdict,
                    input.Entities.FirstOrDefault(e => e.Ref == verdict?.Entity)?.Entity.Id, bound?.EntityId, bound?.Link.ToString() ?? "none");
            }).ToArray(), result?.SentenceChanged ?? false));
        // One claim that cannot be read is dropped alone, never with the others of the message.
        (Plan? Plan, string? Reason) Planned(MemoryClaimProposal claim, int at)
        {
            try { return PlanClaim(input, claim, now, key => review?.For(at, key)); }
            catch (ArgumentException) { return (null, "invalid_structure"); }
        }
        var plans = output.Claims.Select(Planned).ToArray();
        var spoken = SpokenOf(input, output, plans.Select(x => x.Item1), review);
        for (var index = 0; index < output.Claims.Count; index++)
        {
            counters[0]++;
            var (plan, reason) = plans[index];
            if (plan is null) { Skip(reason!); Trace(index, reason!, null); continue; }
            try
            {
                var outcome = await store.WriteAsync(s => WriteClaimAsync(s, source, input, names, spoken, plan, createdInBatch, now, ct), ct);
                // Only after the commit: a rolled-back claim must not leave a phantom entity to reuse.
                foreach (var (key, id) in outcome.NewEntities ?? []) createdInBatch[key] = id;
                Trace(index, outcome.Skip ?? outcome.Action, outcome);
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
            {
                var code = e is MemoryException memory ? memory.Code : "candidate_conflict";
                Skip(code); Trace(index, code, null);
            }
        }
        metrics.MemoryExtractionCandidates.Record(counters[0]);
        return new(counters[0], counters[1], counters[2], counters[3], counters[4], counters[5], counters[6], skipReasons,
            new(output.Model, input.Entities.Select(x => x.Entity.Id).ToArray(), input.Claims.Select(x => x.Record.Id).ToArray(), review?.Verdicts.Count ?? 0, traced));
    }

    // Explicit memory_remember with the flag on: the owner's own statement as a claim, with no model call.
    public async Task<(MemoryRecord Record, bool Deduplicated)> RememberExplicitAsync(string content, DateTimeOffset? validFrom,
        DateTimeOffset? validUntil, ToolExecutionContext context, CancellationToken ct, MemoryMode mode = MemoryMode.Actual, string? timeText = null)
    {
        var now = clock.GetUtcNow();
        var text = MemoryText.Clean(content, MemoryText.MaxContentLength);
        var attributes = new MemoryClaimAttributes(mode, MemoryCertainty.Firm, MemoryBasis.Stated,
            null, null, null, string.IsNullOrWhiteSpace(timeText) ? null : MemoryText.Clean(timeText, 200), MemoryTimePrecision.Unknown);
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
    private static (Plan? Plan, string? Reason) PlanClaim(MemoryClaimExtractionInput input, MemoryClaimProposal p, DateTimeOffset now,
        Func<string, MemoryReferenceVerdict?> second)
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
            .Concat(participantsIn.SelectMany(x => new[] { x.Quote, x.Mention, x.Name, x.Alias }));
        if (stored.Any(MemorySecretGuard.ContainsSecret)) return (null, "secret");
        ReadTime(p.Time, out var from, out var until, out var precision);
        Guid? targetId = null;
        if (p.Operation is "revise" or "correct")
        {
            targetId = input.Claims.FirstOrDefault(c => c.Ref == p.Target)?.Record.Id;
            if (targetId is null) return (null, "invalid_memory_ref");
        }
        // A reinforcement names the claim it repeats. A target that was not offered is ignored: identity matching decides.
        else if (p.Operation == "reinforce")
            targetId = input.Claims.FirstOrDefault(c => c.Ref == p.Target)?.Record.Id;
        var participants = participantsIn.Select(x => PlanParticipantOf(input, x with { Role = ShortRole(x.Role) }, now, second(x.Key))).ToArray();
        // Whoever a reading named counts for "do not learn" and "forget" even when the doubt left nobody linked.
        var heard = participantsIn.SelectMany(x => new[] { x.Entity, second(x.Key)?.Entity, second(x.Key)?.Rival })
            .Select(x => input.Entities.FirstOrDefault(e => e.Ref == x)?.Entity.Id).OfType<Guid>().Distinct().ToArray();
        var extra = new List<string>();
        var effects = new List<(Guid Target, MemoryClaimEffect Effect)>();
        foreach (var effect in p.Effects ?? [])
        {
            var target = input.Claims.FirstOrDefault(c => c.Ref == effect.Target)?.Record.Id;
            if (target is null) extra.Add("invalid_memory_ref");
            else if (!Enum.TryParse<MemoryClaimEffect>(effect.Effect, true, out var parsed)) extra.Add("invalid_structure");
            else effects.Add((target.Value, parsed));
        }
        // What ends a plan is a fact of its own and the plan stays in the history: rewriting or repeating the plan would lose the outcome.
        var operation = p.Operation;
        if (operation is "revise" or "reinforce" && effects.Any(x => x.Target == targetId && Closes(x.Effect) &&
                (x.Effect is not (MemoryClaimEffect.Realizes or MemoryClaimEffect.RealizesOtherWay) || mode == MemoryMode.Actual && certainty == MemoryCertainty.Firm)))
            (operation, targetId) = ("new", null);
        // The new version already says what the message changed in its own target.
        if (operation is "revise" or "correct") effects.RemoveAll(x => x.Target == targetId);
        return (new Plan(operation, text, mode, certainty, basis, p.ReportedBy,
            string.IsNullOrWhiteSpace(p.ReportedVia) ? null : MemoryText.Clean(p.ReportedVia, 200),
            string.IsNullOrWhiteSpace(p.Condition) ? null : MemoryText.Clean(p.Condition, 400),
            from, until, string.IsNullOrWhiteSpace(p.Time?.Text) ? null : MemoryText.Clean(p.Time!.Text!, 200), precision,
            targetId, participants, p.Label, effects, extra, heard), null);
    }

    private static PlanParticipant PlanParticipantOf(MemoryClaimExtractionInput input, MemoryClaimProposalParticipant x, DateTimeOffset now,
        MemoryReferenceVerdict? second)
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
        // Whoever writes the message needs no quote to be recognised.
        if (x.Identity == "owner")
            return new(x.Key, x.Role, mention, support is null ? null : MemoryText.Clean(x.Quote, MemoryText.MaxContentLength), support, true, null, null, MemoryParticipantLink.Resolved);
        if (support is null || string.IsNullOrWhiteSpace(x.Quote))
            return new(x.Key, x.Role, mention, null, null, false, null, null, MemoryParticipantLink.Pending);
        var quote = MemoryText.Clean(x.Quote, MemoryText.MaxContentLength);
        var known = string.IsNullOrWhiteSpace(x.Entity) ? null : input.Entities.FirstOrDefault(e => e.Ref == x.Entity)?.Entity.Id;
        var name = string.IsNullOrWhiteSpace(x.Name) ? x.Mention : x.Name;
        var alias = !string.IsNullOrWhiteSpace(x.Alias) && QuoteFound(input.Current, x.Alias) ? MemoryText.Clean(x.Alias, 200) : null;
        if (second is not null)
        {
            var other = input.Entities.FirstOrDefault(e => e.Ref == second.Entity);
            var (entity, link) = second.Verdict switch
            {
                // Two readings that agree, or one where the first could not decide about someone the conversation brings up.
                "clear" when other is not null && (known == other.Entity.Id || known is null && other.Present) => (other.Entity.Id, MemoryParticipantLink.Resolved),
                "clear" when other is not null && known is null => (other.Entity.Id, MemoryParticipantLink.Probable),
                // The first reading stands alone only when the second one could not be made.
                "failed" when known is not null => (known, MemoryParticipantLink.Probable),
                // Different answers, or a real doubt: nobody is named.
                _ => ((Guid?)null, MemoryParticipantLink.Pending),
            };
            if (entity is not null || x.Identity != "new" || second.Verdict == "ambiguous")
                return new(x.Key, x.Role, mention, quote, support, false, entity, null, link, true, alias);
        }
        return x.Identity switch
        {
            "known" when known is not null => new(x.Key, x.Role, mention, quote, support, false, known, null, MemoryParticipantLink.Resolved, Alias: alias),
            "new" when name is { } n && n.Any(char.IsLetterOrDigit) => new(x.Key, x.Role, mention, quote, support, false, null,
                new MemoryEntity(MemoryText.Clean(name, 200), x.Kind, now), MemoryParticipantLink.Resolved, Alias: alias),
            "unsure" when known is not null => new(x.Key, x.Role, mention, quote, support, false, known, null, MemoryParticipantLink.Probable),
            _ => new(x.Key, x.Role, mention, quote, support, false, null, null, MemoryParticipantLink.Pending),
        };
    }

    // Who this message was found to be about, and the kinds of whoever stayed in doubt.
    private sealed record Spoken(IReadOnlyDictionary<Guid, MemoryParticipantLink> Decided, IReadOnlySet<string> OpenKinds);

    private static Spoken SpokenOf(MemoryClaimExtractionInput input, MemoryClaimExtractionOutput output, IEnumerable<Plan?> plans, MemoryReferenceReview? review)
    {
        var decided = plans.OfType<Plan>().SelectMany(x => x.Participants).Where(x => x.EntityId is not null && x.Link != MemoryParticipantLink.Pending)
            .GroupBy(x => x.EntityId!.Value).ToDictionary(g => g.Key, g => g.Any(x => x.Link == MemoryParticipantLink.Probable) ? MemoryParticipantLink.Probable : MemoryParticipantLink.Resolved);
        var kinds = output.Claims.SelectMany((claim, at) => (claim.Participants ?? []).Select(x => (Said: x, Verdict: review?.For(at, x.Key)))
                .Where(x => x.Verdict is not null || x.Said.Identity == "unsure"))
            .Select(x => input.Entities.FirstOrDefault(e => e.Ref == x.Verdict?.Entity || e.Ref == x.Said.Entity)?.Entity.EntityType ?? (string.IsNullOrWhiteSpace(x.Said.Kind) ? null : MemoryText.Normalize(x.Said.Kind, 40)))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new(decided, kinds);
    }

    private static bool SaysWhole(MemoryNameIndex names, string text, Guid id) =>
        names.Whole(MemoryNameIndex.Words(text)).Any(x => x.Entities.Count == 1 && x.Entities.Contains(id));

    // The role is a label. A wordy one is shortened, never a reason to lose the fact.
    private static string ShortRole(string role)
    {
        const int max = 40;
        var clean = MemoryText.Clean(role, int.MaxValue);
        if (clean.Length <= max) return clean;
        var cut = clean.LastIndexOf(' ', max);
        return (cut > 0 ? clean[..cut] : clean[..max]).Trim();
    }

    // A date that cannot be read costs the date, never the fact: the owner's own expression stays in the text.
    private static void ReadTime(MemoryClaimProposalTime? time, out DateTimeOffset? from, out DateTimeOffset? until, out MemoryTimePrecision precision)
    {
        from = null; until = null; precision = MemoryTimePrecision.Unknown;
        if (time is null) return;
        if (!Enum.TryParse(time.Precision, true, out precision)) precision = MemoryTimePrecision.Unknown;
        from = Instant(time.From, false);
        until = Instant(time.Until, true);
        if (from is not null && until is not null && until <= from || time.From is not null && from is null || time.Until is not null && until is null)
            (from, until, precision) = (null, null, MemoryTimePrecision.Unknown);
    }

    // "2018", "2018-03" and "2018-03-09" name the whole period: as an end, it is over when the next one starts.
    private static DateTimeOffset? Instant(string? value, bool end)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        foreach (var (format, next) in new (string, Func<DateTime, DateTime>)[] { ("yyyy", x => x.AddYears(1)), ("yyyy-MM", x => x.AddMonths(1)), ("yyyy-MM-dd", x => x.AddDays(1)) })
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var period))
            {
                // The last year a date can hold has no next one.
                try { return AtHome(end ? next(period) : period); }
                catch (ArgumentOutOfRangeException) { return null; }
            }
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return null;
        return HasOffset(value) ? parsed : AtHome(parsed.DateTime);
    }

    // A date without an offset is a date where the owner lives, not where the server runs.
    private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById(Aegis.Application.Runtime.RuntimeContextProvider.ReferenceTimeZoneId);
    private static bool HasOffset(string value) => System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), @"T.*(Z|[+-]\d{2}:?\d{2})$");
    private static DateTimeOffset AtHome(DateTime local) => new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Home.GetUtcOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified)));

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

    private async Task<Outcome> WriteClaimAsync(IMemoryStore s, MemoryExtractionSource source, MemoryClaimExtractionInput input, MemoryNameIndex names, Spoken spoken, Plan plan,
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
        if (!await claims.MayLearnFromSourceAsync(existingIds.Concat(sameName).Concat(plan.Heard).ToArray(), source.ObservedAt, ct)) return new Outcome("skip", "restricted");
        var newEntities = new List<(string, Guid)>();
        foreach (var entity in bound.Select(x => x.Participant.NewEntity).OfType<MemoryEntity>()
                     .Where(x => !known.ContainsKey(NewKey(x)) && !taken.ContainsKey(NewKey(x))).DistinctBy(NewKey))
        {
            newEntities.Add((NewKey(entity), entity.Id));
            s.Add(entity);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity, entity.Id, entity.Revision,
                MemoryProjectionOperation.Upsert, now));
        }
        // The sentence follows the links decided here, never the other way round.
        var recentText = string.Join('\n', input.Recent.Select(x => x.Content));
        (bool Reviewed, MemoryClaimTextPerson Person)[] People() => bound.Where(x => !x.Participant.Owner).Select(x => (x.Participant.Reviewed, new MemoryClaimTextPerson(
            x.EntityId is { } id ? names.Entities.GetValueOrDefault(id)?.CanonicalName ?? x.Participant.NewEntity?.CanonicalName : null,
            x.Participant.Mention, x.Link, x.EntityId is { } at ? names.Entities.GetValueOrDefault(at)?.EntityType : null))).ToArray();
        string Sentence(string value) => MemoryClaimText.Reconcile(value, People().Select(x => x.Person).ToArray(), source.Target, recentText, input.OwnerName, names);
        var text = Sentence(plan.Text);
        // Someone the sentence names without listing them is tied with the certainty the rest of the message gives them.
        // Alone of its kind in the conversation, it is the one; among others, or while one of its kind is in doubt, only probable. A name from nowhere stays plain text.
        MemoryParticipantLink? Unsaid(MemoryEntity entity) =>
            spoken.OpenKinds.Contains(entity.EntityType ?? "") ? MemoryParticipantLink.Probable
            : !input.Entities.Any(x => x.Present && x.Entity.Id == entity.Id) ? null
            : !input.Entities.Any(x => x.Present && x.Entity.Id != entity.Id && x.Entity.EntityType == entity.EntityType) ? MemoryParticipantLink.Resolved
            : SaysWhole(names, recentText, entity.Id) ? MemoryParticipantLink.Probable : null;
        var unlisted = names.Whole(MemoryNameIndex.Words(text)).Where(x => x.Entities.Count == 1).Select(x => x.Entities.First()).Distinct()
            .Where(id => id != owner?.Id && bound.All(x => x.EntityId != id))
            .Select(id => (Id: id, Link: SaysWhole(names, source.Target, id) ? MemoryParticipantLink.Resolved
                : spoken.Decided.TryGetValue(id, out var decided) ? decided
                : Unsaid(names.Entities[id])))
            .Where(x => x.Link is not null).ToArray();
        if (unlisted.Length > 0)
        {
            if (!await claims.MayLearnFromSourceAsync(unlisted.Select(x => x.Id).ToArray(), source.ObservedAt, ct)) return new Outcome("skip", "restricted");
            bound = [.. bound, .. unlisted.Select(x => new Bound(new("", "mencionado", names.Entities[x.Id].CanonicalName, null, null, false, x.Id, null, x.Link!.Value), x.Id, x.Link!.Value))];
            text = Sentence(text);
        }
        foreach (var (_, person) in People().Where(x => x.Reviewed)) text = MemoryClaimText.Name(text, person);
        text = MemoryText.Clean(text, MemoryText.MaxContentLength);
        var changed = text != plan.Text;
        plan = plan with { Text = text, Condition = plan.Condition is null ? null : MemoryText.Clean(Sentence(plan.Condition), 400) };
        var reportedId = bound.FirstOrDefault(x => x.Participant.Key == plan.ReportedKey && x.Link == MemoryParticipantLink.Resolved)?.EntityId;
        var attributes = new MemoryClaimAttributes(plan.Mode, plan.Certainty, plan.Basis, reportedId, plan.ReportedVia,
            plan.Condition, plan.TimeText, plan.Precision);
        var keys = bound.Select(x => new MemoryClaimParticipantKey(x.EntityId, x.Participant.Role,
            x.Participant.Mention is null ? null : MemoryText.Normalize(x.Participant.Mention, 200))).ToArray();
        var hash = MemoryClaimIdentity.Hash(plan.Text, keys, attributes);
        // A slow or repeated reading of a message never brings back what the owner has already corrected in it.
        if (await claims.WasCorrectedAwayAsync(MemoryText.Hash(MemoryText.Normalize(plan.Text, MemoryText.MaxContentLength)), bound.Where(x => !x.Participant.Owner).Select(x => x.EntityId).OfType<Guid>().ToArray(), source.UserMessageId, ct))
            return new Outcome("skip", "corrected_away");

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
            // A closing effect ends an intention as a new version, whether its start is past or still ahead.
            var closes = Closes(effect) && target.Mode == MemoryMode.Intended;
            // An older message does not end an intention that a later statement has already moved on.
            if (closes && await claims.LatestStatementAsync(target.Id, ct) is { } latestTarget && latestTarget > source.ObservedAt)
            { extra.Add("stale_target"); continue; }
            await claims.AddEffectAsync(claim.Id, targetId, effect, now, ct);
            if (!closes) continue;
            // A future start cannot stay as a period ending before it begins: the intention ends now without one.
            var from = target.ValidFrom is { } start && start < source.ObservedAt ? start : (DateTimeOffset?)null;
            var next = await claims.ReviseAsync(target.Id, MemorySupersessionKind.Revision, null, from, source.ObservedAt, now, ct);
            await claims.ConfirmByOwnerAsync(next.Id, source.ObservedAt, ct);
            closed++;
            if (activity is not null)
                await activity.RecordAsync(new(source.ConversationId, source.UserMessageId, MemoryActivityKind.Updated,
                    MemoryActivitySource.AutomaticExtraction, MemoryActivityTargetType.MemoryRecord, next.Id, now), ct);
        }
        foreach (var participant in bound.Where(x => x.Link == MemoryParticipantLink.Resolved && x.EntityId is not null && !x.Participant.Owner))
        {
            var id = participant.EntityId!.Value;
            if (participant.Participant.Alias is { } alias) await AddAliasAsync(s, id, alias, names, now, ct);
            // Only a name that belongs to nobody else ties what was left open under it.
            if (participant.Participant.Mention is { } mention && (names.Proves(mention, id) || participant.Participant.NewEntity?.NormalizedName == MemoryText.Normalize(mention, 200)))
                await claims.LinkPendingNameAsync(MemoryText.Normalize(mention, 200), id, now, ct);
        }
        return new Outcome(action, Extras: extra, Graph: graph, Closed: closed, NewEntities: newEntities, ClaimId: claim.Id,
            People: bound.Select(x => new OutcomePerson(x.Participant.Key, x.EntityId, x.Link)).ToArray(), SentenceChanged: changed);
    }

    // Another name the owner declared. A name someone else already carries is not taken: it would make two people one.
    private static async Task AddAliasAsync(IMemoryStore s, Guid entityId, string alias, MemoryNameIndex names, DateTimeOffset now, CancellationToken ct)
    {
        var normalized = MemoryText.Normalize(alias, 200);
        if ((await s.FindCanonicalEntitiesAsync(normalized, ct)).Concat(await s.FindAliasedEntitiesAsync(normalized, ct)).Any()) return;
        if (names.Whole(MemoryNameIndex.Words(alias)).Any(x => x.Count == MemoryNameIndex.Words(alias).Count)) return;
        s.Add(new MemoryEntityAlias(entityId, alias, now));
    }

    private static async Task AddEvidenceAsync(IMemoryStore s, Guid claimId, MemoryExtractionSource source, DateTimeOffset now, CancellationToken ct)
    {
        if (!await s.HasEvidenceAsync(claimId, MemorySourceKind.UserStatement, source.UserMessageId, ct))
            s.Add(new MemoryEvidence(claimId, MemorySourceKind.UserStatement, source.ConversationId, source.UserMessageId, source.ObservedAt, now));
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
        MemoryClaimProposalLabel? Label, IReadOnlyList<(Guid Target, MemoryClaimEffect Effect)> Effects, IReadOnlyList<string> Extra, IReadOnlyList<Guid> Heard);

    private sealed record PlanParticipant(string Key, string Role, string? Mention, string? Quote, Guid? SupportMessageId,
        bool Owner, Guid? EntityId, MemoryEntity? NewEntity, MemoryParticipantLink Link, bool Reviewed = false, string? Alias = null);

    private sealed record Outcome(string Action, string? Skip = null, List<string>? Extras = null, int Graph = 0, int Closed = 0,
        List<(string Key, Guid Id)>? NewEntities = null, Guid? ClaimId = null, IReadOnlyList<OutcomePerson>? People = null, bool SentenceChanged = false);

    private sealed record OutcomePerson(string Key, Guid? EntityId, MemoryParticipantLink Link);
}

// Keys: which reading each participant of each claim took. Verdicts: the readings themselves, one per distinct reference.
public sealed record MemoryReferenceReview(IReadOnlyDictionary<(int Claim, string Participant), string> Keys,
    IReadOnlyDictionary<string, MemoryReferenceVerdict> Verdicts)
{
    public MemoryReferenceVerdict? For(int claim, string participant) =>
        Keys.TryGetValue((claim, participant), out var key) ? Verdicts.GetValueOrDefault(key) : null;
}
