// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Memory;

// Claim-level storage operations (memoria.md seções 2, 2.1, 2.2, 8 e 10). Each write saves its own changes.
// Callers outside the projection workers must serialize writes with the memory write lock (MemoryStore.WriteAsync).
public sealed class MemoryClaimStore(AegisDbContext db) : IMemoryClaimStore
{
    // Effects that end an intention. Shared with MemoryStore's queries, which must read them the same way.
    internal static readonly MemoryClaimEffect[] EndingEffects = [MemoryClaimEffect.Realizes, MemoryClaimEffect.RealizesOtherWay,
        MemoryClaimEffect.Replaces, MemoryClaimEffect.Abandons];

    // Entities that the given ones stand for: the canonical end of each merge chain and every entity merged into it.
    public async Task<IReadOnlySet<Guid>> ResolveEntityGroupAsync(IReadOnlyList<Guid> entityIds, CancellationToken ct)
    {
        var group = new HashSet<Guid>(entityIds);
        var frontier = entityIds.ToArray();
        while (frontier.Length > 0)
        {
            var targets = await db.MemoryEntities.AsNoTracking()
                .Where(e => frontier.Contains(e.Id) && e.MergedIntoId != null)
                .Select(e => e.MergedIntoId!.Value).ToArrayAsync(ct);
            frontier = targets.Where(group.Add).ToArray();
        }
        frontier = group.ToArray();
        while (frontier.Length > 0)
        {
            var sources = await db.MemoryEntities.AsNoTracking()
                .Where(e => e.MergedIntoId != null && frontier.Contains(e.MergedIntoId!.Value))
                .Select(e => e.Id).ToArrayAsync(ct);
            frontier = sources.Where(group.Add).ToArray();
        }
        return group;
    }

    // Claims active now that a resolved or probable participant in the group carries. Pending mentions never count.
    // An intention is listed before its ValidFrom: a plan for later is still a plan now.
    public Task<IReadOnlyList<MemoryRecord>> ActiveClaimsForEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset now, CancellationToken ct) =>
        ActiveClaimsForEntitiesAsync(entityIds, now, int.MaxValue, ct);

    public async Task<IReadOnlyList<MemoryRecord>> ActiveClaimsForEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset now, int limit, CancellationToken ct)
    {
        var group = (await ResolveEntityGroupAsync(entityIds, ct)).Select(x => (Guid?)x).ToArray();
        // An open intention stays listed past its planned end: passing time never ends a plan (see OpenIntentionsAsync).
        return await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active &&
                (r.Mode == MemoryMode.Intended || r.ValidFrom == null || r.ValidFrom <= now) &&
                (r.ValidUntil == null || r.ValidUntil > now || (r.Mode == MemoryMode.Intended && !db.MemoryClaimLinks.Any(l => EndingEffects.Contains(l.Effect) &&
                    db.MemoryRecords.Any(t => t.Id == l.TargetClaimId && (t.LineageId ?? t.Id) == (r.LineageId ?? r.Id))))) &&
                db.MemoryParticipants.Any(p => p.ClaimId == r.Id && p.Link != MemoryParticipantLink.Pending && group.Contains(p.EntityId)))
            .OrderByDescending(r => r.LastConfirmedAt ?? r.CreatedAt).Take(limit).ToArrayAsync(ct);
    }

    // Open plans of the given entities: active intentions not yet ended. Bounded, so a long history cannot flood a prompt.
    public async Task<IReadOnlyList<MemoryRecord>> OpenIntentionsAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset now, int limit, CancellationToken ct)
    {
        var group = (await ResolveEntityGroupAsync(entityIds, ct)).Select(x => (Guid?)x).ToArray();
        // Open means no link of the lineage ends it. A planned period that passed without an outcome stays open: it is not confirmed.
        return await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active && r.Mode == MemoryMode.Intended &&
                (r.ValidUntil == null || r.ValidUntil > now || !db.MemoryClaimLinks.Any(l => EndingEffects.Contains(l.Effect) &&
                    db.MemoryRecords.Any(t => t.Id == l.TargetClaimId && (t.LineageId ?? t.Id) == (r.LineageId ?? r.Id)))) &&
                db.MemoryParticipants.Any(p => p.ClaimId == r.Id && p.Link != MemoryParticipantLink.Pending && group.Contains(p.EntityId)))
            .OrderByDescending(r => r.LastConfirmedAt ?? r.CreatedAt).Take(limit).ToArrayAsync(ct);
    }

    // Effect that ended each intention, found by lineage: the latest ending link of any version wins; Postpones only when nothing ended it.
    public async Task<IReadOnlyDictionary<Guid, MemoryClaimEffect>> IntentionOutcomesAsync(IReadOnlyList<Guid> intentionIds, CancellationToken ct)
    {
        var seeds = (await db.MemoryRecords.AsNoTracking().Where(r => r.Mode == MemoryMode.Intended && intentionIds.Contains(r.Id))
            .Select(r => new { r.Id, Lineage = r.LineageId ?? r.Id }).ToArrayAsync(ct)).DistinctBy(x => x.Id).ToArray();
        if (seeds.Length == 0) return new Dictionary<Guid, MemoryClaimEffect>();
        var lineages = seeds.Select(x => x.Lineage).Distinct().ToArray();
        var links = await (from l in db.MemoryClaimLinks.AsNoTracking()
                join t in db.MemoryRecords.AsNoTracking() on l.TargetClaimId equals t.Id
                where lineages.Contains(t.LineageId ?? t.Id) && (EndingEffects.Contains(l.Effect) || l.Effect == MemoryClaimEffect.Postpones)
                select new { Lineage = t.LineageId ?? t.Id, l.Effect, l.CreatedAt }).ToArrayAsync(ct);
        var byLineage = new Dictionary<Guid, MemoryClaimEffect>();
        foreach (var lineage in lineages)
        {
            var mine = links.Where(x => x.Lineage == lineage).OrderByDescending(x => x.CreatedAt).ToArray();
            var effect = mine.FirstOrDefault(x => EndingEffects.Contains(x.Effect)) ?? mine.FirstOrDefault(x => x.Effect == MemoryClaimEffect.Postpones);
            if (effect is not null) byLineage[lineage] = effect.Effect;
        }
        return seeds.Where(x => byLineage.ContainsKey(x.Lineage)).ToDictionary(x => x.Id, x => byLineage[x.Lineage]);
    }

    // When the owner last stated this claim: the latest message among its evidence. Copies keep the message instant.
    public async Task<DateTimeOffset?> LatestStatementAsync(Guid claimId, CancellationToken ct) =>
        await db.MemoryEvidences.AsNoTracking().Where(e => e.MemoryId == claimId).MaxAsync(e => (DateTimeOffset?)e.ObservedAt, ct);

    // An entity with this name that an earlier attempt of the same message created: a retry reuses it instead of duplicating the person.
    public async Task<MemoryEntity?> FindEntityFromMessageAsync(string normalizedName, string? entityType, Guid messageId, CancellationToken ct)
    {
        var fromMessage = db.MemoryParticipants.Where(p => p.SupportMessageId == messageId && p.EntityId != null).Select(p => p.EntityId!.Value);
        var query = db.MemoryEntities.AsNoTracking().Where(e => fromMessage.Contains(e.Id) && e.NormalizedName == normalizedName);
        query = entityType is null ? query.Where(e => e.EntityType == null) : query.Where(e => e.EntityType == entityType);
        return await query.FirstOrDefaultAsync(ct);
    }

    // Retrieval read (flag on). Without knownAt: the active versions. With knownAt: the versions the Aegis knew at K.
    // Validity is checked at validAt. Erased claims never come back; pending mentions never count.
    public async Task<IReadOnlyList<MemoryRecord>> ClaimsForEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset validAt,
        DateTimeOffset? knownAt, int limit, CancellationToken ct, bool withEnded = false)
    {
        var group = (await ResolveEntityGroupAsync(entityIds, ct)).Select(x => (Guid?)x).ToArray();
        var query = db.MemoryRecords.AsNoTracking().Where(r => r.Status != MemoryStatus.Forgotten &&
                (r.Mode == MemoryMode.Intended || r.ValidFrom == null || r.ValidFrom <= validAt) &&
                (withEnded || r.ValidUntil == null || r.ValidUntil > validAt || (r.Mode == MemoryMode.Intended && !db.MemoryClaimLinks.Any(l => EndingEffects.Contains(l.Effect) &&
                    db.MemoryRecords.Any(t => t.Id == l.TargetClaimId && (t.LineageId ?? t.Id) == (r.LineageId ?? r.Id))))) &&
                db.MemoryParticipants.Any(p => p.ClaimId == r.Id && p.Link != MemoryParticipantLink.Pending && group.Contains(p.EntityId)));
        query = knownAt is null
            ? query.Where(r => r.Status == MemoryStatus.Active)
            : query.Where(r => r.CreatedAt <= knownAt && (r.SupersededAt == null || r.SupersededAt > knownAt));
        return await query.OrderByDescending(r => r.LastConfirmedAt ?? r.CreatedAt).Take(limit).ToArrayAsync(ct);
    }

    // Entities that take part in the given claims (resolved or probable), for expansion through shared claims.
    public async Task<IReadOnlyList<(Guid ClaimId, Guid EntityId)>> ParticipantEntitiesAsync(IReadOnlyList<Guid> claimIds, CancellationToken ct)
    {
        var rows = await db.MemoryParticipants.AsNoTracking()
            .Where(p => claimIds.Contains(p.ClaimId) && p.Link != MemoryParticipantLink.Pending && p.EntityId != null)
            .Select(p => new { p.ClaimId, p.EntityId }).ToArrayAsync(ct);
        return rows.Where(x => x.EntityId is not null).Select(x => (x.ClaimId, x.EntityId!.Value)).ToArray();
    }

    // Claims whose identity is in doubt: a participant linked as probable, not resolved.
    public async Task<IReadOnlySet<Guid>> ProbableClaimIdsAsync(IReadOnlyList<Guid> claimIds, CancellationToken ct) =>
        (await db.MemoryParticipants.AsNoTracking().Where(p => claimIds.Contains(p.ClaimId) && p.Link == MemoryParticipantLink.Probable)
            .Select(p => p.ClaimId).Distinct().ToArrayAsync(ct)).ToHashSet();

    // What the Aegis knew at K: created by K, and not yet superseded or erased at K.
    public async Task<IReadOnlyList<MemoryRecord>> KnownAtAsync(DateTimeOffset knownAt, CancellationToken ct) =>
        await db.MemoryRecords.AsNoTracking().Where(r => r.CreatedAt <= knownAt &&
                (r.SupersededAt == null || r.SupersededAt > knownAt) && (r.ForgottenAt == null || r.ForgottenAt > knownAt))
            .OrderByDescending(r => r.CreatedAt).ToArrayAsync(ct);

    // What was valid at V according to what is known now: only the active versions.
    public async Task<IReadOnlyList<MemoryRecord>> ValidAtGivenKnownNowAsync(DateTimeOffset validAt, CancellationToken ct) =>
        await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active &&
                (r.ValidFrom == null || r.ValidFrom <= validAt) && (r.ValidUntil == null || r.ValidUntil > validAt))
            .OrderByDescending(r => r.CreatedAt).ToArrayAsync(ct);

    public async Task<IReadOnlyList<MemoryParticipant>> FindPendingByMentionAsync(string mention, CancellationToken ct)
    {
        var normalized = MemoryText.Normalize(mention, 200);
        return await db.MemoryParticipants.AsNoTracking()
            .Where(p => p.Link == MemoryParticipantLink.Pending && p.NormalizedMention == normalized).ToArrayAsync(ct);
    }

    public Task<MemoryRecord?> FindActiveByClaimIdentityAsync(string hash, CancellationToken ct) =>
        db.MemoryRecords.AsNoTracking().FirstOrDefaultAsync(x => x.ClaimIdentityHash == hash && x.Status == MemoryStatus.Active, ct);

    // A source may teach about a participant set unless a restriction covers all of its entities.
    // DoNotLearn blocks every source. ForgetLimit blocks only sources created before its limit.
    public async Task<bool> MayLearnFromSourceAsync(IReadOnlyList<Guid> participantIds, DateTimeOffset sourceCreatedAt, CancellationToken ct)
    {
        var restrictions = await db.MemoryRestrictions.AsNoTracking()
            .Where(r => r.Kind == MemoryRestrictionKind.DoNotLearn || r.Kind == MemoryRestrictionKind.ForgetLimit)
            .ToArrayAsync(ct);
        // Merging adds up restrictions (section 2.2/8): an entity stands for everything merged with it.
        var present = await ResolveEntityGroupAsync(participantIds, ct);
        return !restrictions.Any(r => r.EntityIds.All(present.Contains) &&
            (r.Kind == MemoryRestrictionKind.DoNotLearn || sourceCreatedAt < r.LimitAt));
    }

    public async Task<bool> IsContextExcludedAsync(Guid messageId, CancellationToken ct) =>
        await db.MemoryContextExclusions.AnyAsync(x => x.MessageId == messageId, ct);

    // Section 8: entities that carry this name or alias. Merged-away and retired entities are not offered.
    public async Task<IReadOnlyList<MemoryEntity>> FindEntitiesByNameAsync(string name, CancellationToken ct)
    {
        var normalized = MemoryText.Normalize(name, 200);
        var aliased = db.MemoryEntityAliases.Where(a => a.NormalizedAlias == normalized).Select(a => a.EntityId);
        return await db.MemoryEntities.AsNoTracking().Where(e => e.RetiredAt == null && e.MergedIntoId == null &&
            (e.NormalizedName == normalized || aliased.Contains(e.Id))).ToArrayAsync(ct);
    }

    // The active claims that one of the entity's group takes part in, the live links that touch the group, and the claims shared with others.
    public async Task<MemoryForgetReach> MeasureForgetReachAsync(Guid entityId, CancellationToken ct)
    {
        var ids = (await ResolveEntityGroupAsync([entityId], ct)).ToArray();
        var group = ids.Select(x => (Guid?)x).ToArray();
        var claims = await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active &&
            db.MemoryParticipants.Any(p => p.ClaimId == r.Id && group.Contains(p.EntityId))).Select(r => r.Id).ToListAsync(ct);
        // A memory written before the entity existed names it only in the text.
        var names = await new MemoryStore(db).ListEntityNamesAsync(ct);
        foreach (var record in await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active && !claims.Contains(r.Id)).ToArrayAsync(ct))
            if (MemoryClaimRetriever.UnambiguousMentions(names, record.Content).Any(e => ids.Contains(e.Id))) claims.Add(record.Id);
        var shared = await db.MemoryParticipants.AsNoTracking().Where(p => claims.Contains(p.ClaimId) && p.EntityId != null &&
            !group.Contains(p.EntityId)).Select(p => p.ClaimId).Distinct().CountAsync(ct);
        var relations = await db.MemoryRelations.AsNoTracking().Where(r => r.Status == MemoryStatus.Active &&
            (ids.Contains(r.SubjectEntityId) || ids.Contains(r.ObjectEntityId))).Select(r => r.Id).ToArrayAsync(ct);
        return new(claims, relations, shared);
    }

    // Erases every claim in the reach (all versions), forgets the links and leaves a forget limit on the entity.
    // The caller owns the write lock and the transaction; the other people's independent claims are not touched.
    public async Task<IReadOnlyList<Guid>> EraseEntityAsync(Guid entityId, DateTimeOffset now, CancellationToken ct)
    {
        var reach = await MeasureForgetReachAsync(entityId, ct);
        foreach (var claimId in reach.ClaimIds) await EraseLineageAsync(claimId, MemoryForgetReason.OwnerRequest, now, ct);
        foreach (var relation in await db.MemoryRelations.Where(r => reach.RelationIds.Contains(r.Id)).ToArrayAsync(ct))
            if (relation.Forget(now)) db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph,
                MemoryAggregateType.MemoryRelation, relation.Id, relation.Revision, MemoryProjectionOperation.Delete, now));
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.ForgetLimit, [entityId], null, now, now));
        await db.SaveChangesAsync(ct);
        return reach.ClaimIds;
    }

    public async Task SetRestrictionAsync(MemoryRestrictionKind kind, Guid entityId, DateTimeOffset now, CancellationToken ct)
    {
        var same = (await db.MemoryRestrictions.Where(r => r.Kind == kind).ToArrayAsync(ct)).Any(r => r.EntityIds.Length == 1 && r.EntityIds[0] == entityId);
        if (same) return;
        db.MemoryRestrictions.Add(new MemoryRestriction(kind, [entityId], null, null, now));
        await db.SaveChangesAsync(ct);
    }

    // Lifts "do not learn" and "do not mention" for the entity and what is merged with it. A forget limit is never lifted.
    public async Task<int> LiftRestrictionsAsync(Guid entityId, CancellationToken ct)
    {
        var group = await ResolveEntityGroupAsync([entityId], ct);
        var rows = (await db.MemoryRestrictions.Where(r => r.Kind == MemoryRestrictionKind.DoNotLearn || r.Kind == MemoryRestrictionKind.DoNotMention)
            .ToArrayAsync(ct)).Where(r => r.EntityIds.All(group.Contains)).ToArray();
        db.MemoryRestrictions.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Length;
    }

    public async Task<IReadOnlySet<Guid>> DoNotMentionEntitiesAsync(CancellationToken ct)
    {
        var ids = (await db.MemoryRestrictions.AsNoTracking().Where(r => r.Kind == MemoryRestrictionKind.DoNotMention).ToArrayAsync(ct))
            .SelectMany(r => r.EntityIds).Distinct().ToArray();
        return ids.Length == 0 ? new HashSet<Guid>() : await ResolveEntityGroupAsync(ids, ct);
    }

    public async Task ExcludeFromContextAsync(IReadOnlyList<Guid> messageIds, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var ids = messageIds.Distinct().ToArray();
        var existing = (await db.MemoryContextExclusions.Where(x => ids.Contains(x.MessageId))
            .Select(x => x.MessageId).ToArrayAsync(ct)).ToHashSet();
        foreach (var id in ids.Where(id => !existing.Contains(id)))
            db.MemoryContextExclusions.Add(new MemoryContextExclusion(id, reason, now));
        await db.SaveChangesAsync(ct);
    }

    // Creates a claim with its participants and the identity hash used for exact deduplication.
    public async Task<MemoryRecord> CreateClaimAsync(MemoryRecord claim, IReadOnlyList<MemoryParticipant> participants, DateTimeOffset now, CancellationToken ct)
    {
        if (participants.Any(p => p.ClaimId != claim.Id)) throw new ArgumentException("Participante não pertence à afirmação.");
        db.MemoryRecords.Add(claim);
        foreach (var participant in participants) db.MemoryParticipants.Add(participant);
        claim.SetClaimIdentityHash(IdentityOf(claim, participants));
        db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord,
            claim.Id, claim.Revision, MemoryProjectionOperation.Upsert, now));
        await db.SaveChangesAsync(ct);
        return claim;
    }

    // Bitemporal change: the old version is superseded and a new version of the same lineage takes the change.
    // Participants and evidence are copied to the new version unless replacement participants or attributes are given.
    // Relations that only the old version supported are forgotten, as the other supersession paths do.
    public async Task<MemoryRecord> ReviseAsync(Guid recordId, MemorySupersessionKind kind, string? content,
        DateTimeOffset? validFrom, DateTimeOffset? validUntil, DateTimeOffset now, CancellationToken ct,
        MemoryClaimAttributes? attributes = null, IReadOnlyList<MemoryParticipant>? participants = null) =>
        (await ReviseCorrectionAsync(recordId, kind, content, validFrom, validUntil, now, ct, attributes, participants)).Record;

    // Relations of the old version are recreated on the new one when the statement is the same up to the swapped names,
    // it is stated as fact, and both ends are resolved participants of the new version.
    public async Task<MemoryClaimRevision> ReviseCorrectionAsync(Guid recordId, MemorySupersessionKind kind, string? content,
        DateTimeOffset? validFrom, DateTimeOffset? validUntil, DateTimeOffset now, CancellationToken ct,
        MemoryClaimAttributes? attributes = null, IReadOnlyList<MemoryParticipant>? participants = null, IReadOnlyList<MemoryClaimSwap>? swaps = null)
    {
        // Inside MemoryStore.WriteAsync the transaction already belongs to the caller; EF rejects a second one.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var old = await db.MemoryRecords.FirstOrDefaultAsync(x => x.Id == recordId, ct) ?? throw new KeyNotFoundException("Memória não encontrada.");
        var next = old.Revise(kind, now, content, validFrom, validUntil, attributes);
        var sourceParticipants = participants ?? await db.MemoryParticipants.Where(p => p.ClaimId == old.Id).ToArrayAsync(ct);
        db.MemoryRecords.Add(next);
        var copies = sourceParticipants.Select(p => p.CopyFor(next.Id, now)).ToArray();
        foreach (var copy in copies) db.MemoryParticipants.Add(copy);
        next.SetClaimIdentityHash(IdentityOf(next, copies));
        foreach (var evidence in await db.MemoryEvidences.Where(e => e.MemoryId == old.Id).ToArrayAsync(ct))
            db.MemoryEvidences.Add(new MemoryEvidence(next.Id, evidence.SourceKind, evidence.SourceConversationId, evidence.SourceMessageId, evidence.ObservedAt, now));
        db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord,
            old.Id, old.Revision, MemoryProjectionOperation.Delete, now));
        db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord,
            next.Id, next.Revision, MemoryProjectionOperation.Upsert, now));
        var legacy = new MemoryStore(db);
        var forgotten = new List<MemoryRelation>();
        foreach (var relation in await legacy.FindRelationsExclusivelySupportedByMemoryAsync(old.Id, now, ct))
            if (relation.Forget(now))
            {
                forgotten.Add(relation);
                db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph,
                    MemoryAggregateType.MemoryRelation, relation.Id, relation.Revision, MemoryProjectionOperation.Delete, now));
            }
        await db.SaveChangesAsync(ct);
        // The partial unique index allows one active version per lineage, so the lineage joins once the old version is no longer active.
        next.JoinLineage(old.LineageId ?? old.Id);
        await db.SaveChangesAsync(ct);
        // Recreated after the save above, so AddRelationAsync does not reuse the relation that was just forgotten.
        var resolved = sourceParticipants.Where(p => p.Link == MemoryParticipantLink.Resolved && p.EntityId is not null)
            .Select(p => p.EntityId!.Value).ToHashSet();
        var moved = (swaps ?? []).Where(s => s.FromEntityId is not null).ToDictionary(s => s.FromEntityId!.Value, s => s.ToEntityId);
        var sameText = MemoryClaimCorrection.SameAfterSwaps(old.Content, next.Content, swaps ?? []);
        var stated = (next.Mode ?? MemoryMode.Actual) == MemoryMode.Actual && (next.Certainty ?? MemoryCertainty.Firm) == MemoryCertainty.Firm &&
            (next.Basis ?? MemoryBasis.Stated) == MemoryBasis.Stated;
        var kept = 0;
        foreach (var relation in forgotten)
        {
            var subject = moved.GetValueOrDefault(relation.SubjectEntityId, relation.SubjectEntityId);
            var target = moved.GetValueOrDefault(relation.ObjectEntityId, relation.ObjectEntityId);
            if (!stated || !sameText || subject == target || !resolved.Contains(subject) || !resolved.Contains(target)) continue;
            await AddRelationAsync(subject, relation.Predicate, target, next.ValidFrom, next.ValidUntil, next.Id, now, ct);
            kept++;
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
        return new MemoryClaimRevision(next, kept, forgotten.Count - kept);
    }

    public async Task<IReadOnlyList<MemoryParticipant>> ParticipantsOfAsync(Guid claimId, CancellationToken ct) =>
        await db.MemoryParticipants.Where(p => p.ClaimId == claimId).ToArrayAsync(ct);

    // Shortcut: the sister claims are the active claims with an evidence from one of the same messages. Upgrade: an index on evidence message ids, if correction gets slow.
    public async Task<IReadOnlyList<MemoryRecord>> RelatedClaimsAsync(Guid claimId, IReadOnlyList<Guid> entityIds, IReadOnlyList<string> mentions, int limit, CancellationToken ct)
    {
        var messages = await db.MemoryEvidences.AsNoTracking().Where(e => e.MemoryId == claimId && e.SourceMessageId != null)
            .Select(e => e.SourceMessageId!.Value).Distinct().ToArrayAsync(ct);
        if (messages.Length == 0) return [];
        var people = entityIds.Select(x => (Guid?)x).ToArray();
        var names = mentions.ToArray();
        var sisters = await db.MemoryEvidences.AsNoTracking().Where(e => e.MemoryId != claimId && e.SourceMessageId != null && messages.Contains(e.SourceMessageId.Value))
            .Select(e => e.MemoryId).Distinct().ToArrayAsync(ct);
        var holders = await db.MemoryParticipants.AsNoTracking().Where(p => sisters.Contains(p.ClaimId) &&
            (people.Contains(p.EntityId) || (p.EntityId == null && p.Link == MemoryParticipantLink.Pending && p.NormalizedMention != null && names.Contains(p.NormalizedMention))))
            .Select(p => p.ClaimId).Distinct().ToArrayAsync(ct);
        return await db.MemoryRecords.AsNoTracking().Where(r => holders.Contains(r.Id) && r.Status == MemoryStatus.Active)
            .OrderBy(r => r.CreatedAt).Take(limit).ToArrayAsync(ct);
    }

    public Task<bool> WasCorrectedAwayAsync(string normalizedContentHash, IReadOnlyList<Guid> entityIds, Guid messageId, CancellationToken ct) =>
        db.MemoryRecords.AsNoTracking().AnyAsync(x => x.Status == MemoryStatus.Superseded && x.SupersessionKind == MemorySupersessionKind.Correction &&
            db.MemoryEvidences.Any(e => e.MemoryId == x.Id && e.SourceMessageId == messageId) &&
            (x.ContentHash == normalizedContentHash || db.MemoryParticipants.Any(p => p.ClaimId == x.Id && p.EntityId != null && entityIds.Contains(p.EntityId.Value) &&
                // Someone the correction kept is not someone it removed.
                !db.MemoryParticipants.Any(k => k.EntityId == p.EntityId && db.MemoryRecords.Any(r => r.Id == k.ClaimId && r.Id != x.Id && r.LineageId == x.LineageId && r.Status == MemoryStatus.Active)))), ct);

    // Storage-level erasure of every version of the claim. Keeps ids, dates and status; removes texts, hashes and
    // the context copies of the texts. Keeps the reason code. Joins the caller's transaction when one is open.
    public async Task EraseLineageAsync(Guid recordId, MemoryForgetReason reason, DateTimeOffset now, CancellationToken ct)
    {
        var seed = await db.MemoryRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == recordId, ct) ?? throw new KeyNotFoundException("Memória não encontrada.");
        // Inside MemoryStore.WriteAsync the transaction already belongs to the caller; EF rejects a second one.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var versions = await LoadVersionsAsync(seed, ct);
        var versionIds = versions.Select(x => x.Id).ToArray();
        var participants = await db.MemoryParticipants.Where(p => versionIds.Contains(p.ClaimId)).ToArrayAsync(ct);
        // Section 8: the texts still exist here, so the messages that repeat them are found before they go.
        await ExcludeRepeatingMessagesAsync(versionIds, participants, now, ct);
        // Section 8: the forget limit keeps an older statement about these people from being learned again.
        var entityIds = participants.Where(p => p.EntityId is not null).Select(p => p.EntityId!.Value).Distinct().ToArray();
        if (entityIds.Length > 0) db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.ForgetLimit, entityIds, null, now, now));
        foreach (var version in versions)
        {
            if (!version.Erase(now, reason)) continue;
            db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord,
                version.Id, version.Revision, MemoryProjectionOperation.Delete, now));
        }
        foreach (var participant in participants)
            participant.Erase(now);
        await EraseContextCopiesAsync(versionIds, now, ct);
        await db.SaveChangesAsync(ct);
        // Graph relations supported only by erased versions go away, as the logical forget already does.
        var legacy = new MemoryStore(db);
        foreach (var versionId in versionIds)
            foreach (var relation in await legacy.FindRelationsExclusivelySupportedByMemoryAsync(versionId, now, ct))
                if (relation.Forget(now)) db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph,
                    MemoryAggregateType.MemoryRelation, relation.Id, relation.Revision, MemoryProjectionOperation.Delete, now));
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    // Shortcut: a message repeats the claim when it is a recorded source of a version or contains a participant quote of
    // at least 12 characters. Bounded per forget. Upgrade: paraphrase matching by a model, if real data shows misses.
    private const int MinRepeatedQuote = 12;
    private const int MaxExcludedMessages = 200;
    private async Task ExcludeRepeatingMessagesAsync(Guid[] versionIds, MemoryParticipant[] participants, DateTimeOffset now, CancellationToken ct)
    {
        var sources = participants.Where(p => p.SupportMessageId is not null).Select(p => p.SupportMessageId!.Value)
            .Concat(await db.MemoryEvidences.Where(e => versionIds.Contains(e.MemoryId) && e.SourceMessageId != null)
                .Select(e => e.SourceMessageId!.Value).ToArrayAsync(ct))
            .ToHashSet();
        foreach (var quote in participants.Select(p => p.Quote).Where(q => q is { Length: >= MinRepeatedQuote }).Distinct())
            sources.UnionWith(await db.ChatMessages.Where(m => m.Content.Contains(quote!)).Select(m => m.Id)
                .Take(MaxExcludedMessages).ToArrayAsync(ct));
        if (sources.Count > 0) await ExcludeFromContextAsync(sources.Take(MaxExcludedMessages).ToArray(), "owner_forget", now, ct);
    }

    // Merge points `sourceId` at `targetId`. Refuses self, an already merged source and any cycle; the chain from the target must not reach the source.
    public async Task MergeEntitiesAsync(Guid sourceId, Guid targetId, DateTimeOffset now, CancellationToken ct)
    {
        if (sourceId == targetId) throw new InvalidOperationException("Entidade não pode ser unida a si mesma.");
        var source = await FindEntityAsync(sourceId, ct);
        await FindEntityAsync(targetId, ct);
        if (source.MergedIntoId is not null) throw new InvalidOperationException("Entidade já está unida a outra.");
        var seen = new HashSet<Guid>();
        for (var cursor = targetId; ;)
        {
            if (cursor == sourceId || !seen.Add(cursor)) throw new InvalidOperationException("União criaria ciclo.");
            var next = await db.MemoryEntities.AsNoTracking().Where(e => e.Id == cursor).Select(e => e.MergedIntoId).FirstAsync(ct);
            if (next is null) break;
            cursor = next.Value;
        }
        source.MergeInto(targetId, now);
        db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity,
            source.Id, source.Revision, MemoryProjectionOperation.Upsert, now));
        await db.SaveChangesAsync(ct);
    }

    // Separating keeps every restriction of the merged group on both sides (memoria.md 8), and links made after
    // the merge go back to probable, since they were resolved on the group (2.2).
    public async Task UnmergeEntityAsync(Guid entityId, DateTimeOffset now, CancellationToken ct)
    {
        var entity = await FindEntityAsync(entityId, ct);
        if (entity.MergedIntoId is null) return;
        var otherSide = entity.MergedIntoId.Value;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var merged = await ResolveEntityGroupAsync([entityId], ct);
        var restrictions = (await db.MemoryRestrictions.AsNoTracking().ToArrayAsync(ct)).Where(r => r.EntityIds.All(merged.Contains)).ToArray();
        var linkedSince = entity.MergedAt ?? DateTimeOffset.MinValue;
        var groupIds = merged.Select(x => (Guid?)x).ToArray();
        foreach (var link in await db.MemoryParticipants.Where(p => p.Link == MemoryParticipantLink.Resolved && p.CreatedAt >= linkedSince && groupIds.Contains(p.EntityId)).ToArrayAsync(ct))
            link.BecomeProbable(now);
        entity.Unmerge(now);
        db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity,
            entity.Id, entity.Revision, MemoryProjectionOperation.Upsert, now));
        await db.SaveChangesAsync(ct);
        var side = await ResolveEntityGroupAsync([entityId], ct);
        var other = await ResolveEntityGroupAsync([otherSide], ct);
        foreach (var restriction in restrictions)
        {
            if (!restriction.EntityIds.All(side.Contains)) db.MemoryRestrictions.Add(new MemoryRestriction(restriction.Kind, [entityId], restriction.ConversationId, restriction.LimitAt, now));
            if (!restriction.EntityIds.All(other.Contains)) db.MemoryRestrictions.Add(new MemoryRestriction(restriction.Kind, [otherSide], restriction.ConversationId, restriction.LimitAt, now));
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public Task<MemoryEntity?> FindOwnerAsync(CancellationToken ct) =>
        db.MemoryEntities.FirstOrDefaultAsync(x => x.IsOwner && x.MergedIntoId == null, ct);

    // Only the owner's own confirmation moves LastConfirmedAt; reads never do.
    public async Task ConfirmByOwnerAsync(Guid claimId, DateTimeOffset now, CancellationToken ct)
    {
        var claim = await db.MemoryRecords.FirstAsync(x => x.Id == claimId, ct);
        claim.ConfirmedByOwner(now);
        await db.SaveChangesAsync(ct);
    }

    // A name left open is tied, as probable, once that name belongs to one known entity. The caller proves the name is unique;
    // a pronoun or a role is never tied afterwards: the same word points to someone else a few messages later.
    public async Task<int> LinkPendingNameAsync(string name, Guid entityId, DateTimeOffset now, CancellationToken ct)
    {
        var tracked = await db.MemoryParticipants.Where(p => p.Link == MemoryParticipantLink.Pending && p.EntityId == null && p.NormalizedMention == name &&
            db.MemoryRecords.Any(r => r.Id == p.ClaimId && r.Status == MemoryStatus.Active)).ToArrayAsync(ct);
        foreach (var participant in tracked) participant.Enrich(entityId, MemoryParticipantLink.Probable, now);
        await db.SaveChangesAsync(ct);
        return tracked.Length;
    }

    // What earlier messages of a conversation taught, newest first, and who each message was about (certain links only).
    public async Task<IReadOnlyList<MemoryRecord>> ConversationClaimsAsync(Guid conversationId, DateTimeOffset until, int limit, CancellationToken ct) =>
        await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active &&
                db.MemoryEvidences.Any(e => e.MemoryId == r.Id && e.SourceConversationId == conversationId && e.ObservedAt <= until))
            .OrderByDescending(r => r.LastConfirmedAt ?? r.CreatedAt).Take(limit).ToArrayAsync(ct);

    public async Task<IReadOnlyList<(Guid MessageId, Guid EntityId)>> MessageEntitiesAsync(IReadOnlyList<Guid> messageIds, CancellationToken ct)
    {
        var ids = messageIds.Select(x => (Guid?)x).ToArray();
        var rows = await db.MemoryParticipants.AsNoTracking().Where(p => ids.Contains(p.SupportMessageId) && p.EntityId != null && p.Link == MemoryParticipantLink.Resolved &&
                db.MemoryRecords.Any(r => r.Id == p.ClaimId && r.Status == MemoryStatus.Active))
            .Select(p => new { p.SupportMessageId, p.EntityId }).Distinct().ToArrayAsync(ct);
        return rows.Select(x => (x.SupportMessageId!.Value, x.EntityId!.Value)).ToArray();
    }

    public async Task AddEffectAsync(Guid sourceClaimId, Guid targetClaimId, MemoryClaimEffect effect, DateTimeOffset now, CancellationToken ct)
    {
        db.MemoryClaimLinks.Add(new MemoryClaimLink(sourceClaimId, targetClaimId, effect, now));
        await db.SaveChangesAsync(ct);
    }

    // Graph relation for one claim. An active relation with the same ends is reused and only gains evidence.
    public async Task<bool> AddRelationAsync(Guid subjectId, string predicate, Guid objectId, DateTimeOffset? validFrom,
        DateTimeOffset? validUntil, Guid claimId, DateTimeOffset now, CancellationToken ct)
    {
        var candidate = new MemoryRelation(subjectId, predicate, objectId, validFrom, validUntil, now);
        var existing = await db.MemoryRelations.FirstOrDefaultAsync(r => r.SubjectEntityId == subjectId &&
            r.Predicate == candidate.Predicate && r.ObjectEntityId == objectId && r.Status == MemoryStatus.Active, ct);
        if (existing is not null)
        {
            if (!await db.MemoryRelationEvidences.AnyAsync(x => x.RelationId == existing.Id && x.MemoryId == claimId, ct))
                db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(existing.Id, claimId, now));
            await db.SaveChangesAsync(ct);
            return false;
        }
        db.MemoryRelations.Add(candidate);
        db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(candidate.Id, claimId, now));
        db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryRelation,
            candidate.Id, candidate.Revision, MemoryProjectionOperation.Upsert, now));
        await db.SaveChangesAsync(ct);
        return true;
    }

    // The partial unique index allows only one owner entity.
    public async Task MarkOwnerAsync(Guid entityId, DateTimeOffset now, CancellationToken ct)
    {
        var entity = await FindEntityAsync(entityId, ct);
        entity.MarkOwner(now);
        await db.SaveChangesAsync(ct);
    }

    // Every version of the claim: the seed's lineage, and versions linked by supersession in either direction,
    // including rows written before lineage existed and rows of the older correction path with their own lineage.
    private async Task<MemoryRecord[]> LoadVersionsAsync(MemoryRecord seed, CancellationToken ct)
    {
        var lineages = new HashSet<Guid> { seed.LineageId ?? seed.Id };
        var found = new Dictionary<Guid, MemoryRecord>();
        var frontier = new HashSet<Guid> { seed.Id };
        while (frontier.Count > 0)
        {
            var ids = frontier.ToArray();
            var nullableIds = frontier.Select(x => (Guid?)x).ToArray();
            var nullableLineages = lineages.Select(x => (Guid?)x).ToArray();
            var rows = await db.MemoryRecords.Where(x => ids.Contains(x.Id) || nullableIds.Contains(x.SupersededById) || nullableLineages.Contains(x.LineageId)).ToArrayAsync(ct);
            frontier = new HashSet<Guid>();
            foreach (var row in rows.Where(r => !found.ContainsKey(r.Id)))
            {
                found[row.Id] = row;
                frontier.Add(row.Id);
                if (row.SupersededById is { } replacement) frontier.Add(replacement);
                if (row.LineageId is { } lineage) lineages.Add(lineage);
            }
        }
        return found.Values.ToArray();
    }

    // Context copies of erased texts: references to the versions go, and cached search results that carry them lose their data.
    // shortcut: search results are matched in memory because DataJson is jsonb, with no text index; upgrade to an index on the memory ids when selections pile up.
    private async Task EraseContextCopiesAsync(Guid[] versionIds, DateTimeOffset now, CancellationToken ct)
    {
        var keys = versionIds.Select(x => x.ToString()).ToArray();
        db.ToolContextEntries.RemoveRange(await db.ToolContextEntries.Where(x => x.Scope == "memory" && x.EntryType == "memory_reference" && keys.Contains(x.Key)).ToArrayAsync(ct));
        foreach (var selection in await db.ToolContextEntries.Where(x => x.Scope == "memory" && x.EntryType == "memory_selection").ToArrayAsync(ct))
            if (keys.Any(key => selection.DataJson.Contains(key, StringComparison.Ordinal))) selection.ClearData("[]", now);
    }

    private async Task<MemoryEntity> FindEntityAsync(Guid id, CancellationToken ct) =>
        await db.MemoryEntities.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException("Entidade não encontrada.");

    private static string IdentityOf(MemoryRecord claim, IEnumerable<MemoryParticipant> participants) =>
        MemoryClaimIdentity.Hash(claim.Content, participants.Select(p => new MemoryClaimParticipantKey(p.EntityId, p.Role, p.NormalizedMention)),
            claim.ToAttributes());
}
