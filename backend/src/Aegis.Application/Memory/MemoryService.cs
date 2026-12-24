// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

public sealed class MemoryService(IMemoryStore store, TimeProvider clock, AegisMetrics metrics,
    MemorySemanticSearch? semantic = null, MemoryHybridRetriever? hybrid = null,
    IMemoryActivityStore? activity = null, MemoryAutomaticOptions? automatic = null, MemoryClaimIngestionService? claims = null,
    IMemoryClaimStore? claimStore = null)
{
    private bool ClaimsOn => claimStore is not null && automatic?.ClaimsEnabled == true;
    public bool ClaimsEnabled => ClaimsOn;
    public const int DefaultSearchLimit = 10;
    public const int MaxSearchLimit = 30;
    public Task<string?> GetContextAsync(Guid conversationId, CancellationToken ct) => store.GetContextAsync(conversationId, clock.GetUtcNow(), ct);
    public Task<MemoryObservedContextResult> GetContextResultAsync(Guid conversationId, CancellationToken ct) =>
        store.GetContextResultAsync(conversationId, clock.GetUtcNow(), ct);

    public async Task RecordConsultedAsync(ToolExecutionContext context, IReadOnlyList<Guid> memoryIds,
        IReadOnlyList<Guid> relationIds, CancellationToken ct)
    {
        if (activity is null) return;
        var now = clock.GetUtcNow();
        foreach (var id in memoryIds.Distinct())
            await activity.RecordAsync(new(context.ConversationId, context.UserMessageId,
                MemoryActivityKind.Consulted, MemoryActivitySource.ExplicitTool,
                MemoryActivityTargetType.MemoryRecord, id, now), ct);
        foreach (var id in relationIds.Distinct())
            await activity.RecordAsync(new(context.ConversationId, context.UserMessageId,
                MemoryActivityKind.Consulted, MemoryActivitySource.ExplicitTool,
                MemoryActivityTargetType.MemoryRelation, id, now), ct);
    }

    public async Task<(MemoryRecord Record, bool Deduplicated)> RememberAsync(string content, DateTimeOffset? validFrom, DateTimeOffset? validUntil, ToolExecutionContext context, CancellationToken ct,
        MemoryMode mode = MemoryMode.Actual, string? timeText = null)
    {
        MemorySecretGuard.RejectIfSecret(content);
        if (timeText is not null) MemorySecretGuard.RejectIfSecret(timeText);
        // Flag on: the same claim path as extraction, with no model call (the owner stated it explicitly).
        if (automatic?.ClaimsEnabled == true && claims is not null)
            return await claims.RememberExplicitAsync(content, validFrom, validUntil, context, ct, mode, timeText);
        var now = clock.GetUtcNow();
        var candidate = new MemoryRecord(content, validFrom, validUntil, now);
        var result = await store.WriteAsync(async s =>
        {
            var resolved = MemoryTemporal.Resolve(await s.FindActiveByHashAllAsync(candidate.ContentHash, ct),
                candidate, now, validFrom is null && validUntil is null);
            var existing = resolved.Existing;
            candidate = resolved.Candidate;
            var record = existing ?? candidate;
            if (existing is null)
            {
                s.Add(record);
                s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord, record.Id, record.Revision, MemoryProjectionOperation.Upsert, now));
            }
            if (!await s.HasEvidenceAsync(record.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                s.Add(new MemoryEvidence(record.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
            await s.ObserveAsync(context.ConversationId, [record], "memory_remember", now, ct);
            if (activity is not null)
                await activity.RecordAsync(new(context.ConversationId, context.UserMessageId,
                    MemoryActivityKind.Created, MemoryActivitySource.ExplicitTool,
                    MemoryActivityTargetType.MemoryRecord, record.Id, now), ct);
            return (record, existing is not null);
        }, ct);
        if (result.Item2) metrics.MemoryDeduplicated.Add(1); else { metrics.MemoryCreated.Add(1); metrics.MemoryProjectionJobsCreated.Add(1); }
        return result;
    }

    public async Task<IReadOnlyList<MemoryRecord>> SearchAsync(string query, int limit, Guid conversationId, CancellationToken ct) =>
        (await SearchWithModeAsync(query, limit, conversationId, ct)).Results;

    public async Task<(IReadOnlyList<MemoryRecord> Results, string Mode)> SearchWithModeAsync(string query, int limit, Guid conversationId, CancellationToken ct)
    {
        var result = await SearchHybridAsync(query, limit, null, conversationId, ct);
        return (result.Memories, result.Mode);
    }

    public async Task<MemoryHybridResult> SearchHybridAsync(string query, int limit, DateTimeOffset? asOf,
        Guid conversationId, CancellationToken ct)
    {
        if (limit is < 1 or > MaxSearchLimit) throw new ArgumentException("Limite deve estar entre 1 e 30.");
        var clean = MemoryText.Clean(query, 200);
        var now = clock.GetUtcNow();
        MemoryHybridResult result;
        if (hybrid is not null) result = await hybrid.SearchAsync(clean, limit, asOf, false, ct);
        else if (semantic is not null)
        {
            var (ranked, mode) = await semantic.SearchDetailedAsync(clean, limit, asOf ?? now, 0.45, ct);
            result = new(ranked.Select(x => x.Record).ToArray(), [], mode);
        }
        else result = new(await store.SearchAsync(clean, limit, asOf ?? now, ct), [], "canonical_text_fallback");
        await store.ObserveAsync(conversationId, result.Memories, "memory_search", now, ct);
        metrics.MemorySearches.Add(1); metrics.MemorySearchResults.Record(result.Memories.Count);
        return result;
    }

    // Claims path of memory_update (section 2): who, what, when and how certain. Nothing is written when the identity is ambiguous or restricted.
    public async Task<MemoryClaimCorrectionResult> CorrectClaimAsync(Guid id, string content, MemoryClaimCorrectionInput input, ToolExecutionContext context, CancellationToken ct)
    {
        MemorySecretGuard.RejectIfSecret(content);
        var claims = claimStore!;
        var now = clock.GetUtcNow();
        var outcome = await store.WriteAsync(async s =>
        {
            if (!await s.WasObservedAsync(context.ConversationId, id, now, ct)) throw new MemoryException("memory_reference_required", "Consulte memory_search e escolha uma memória inequívoca e ainda válida.");
            var old = await s.FindRecordAsync(id, ct);
            if (old is null || old.Status != MemoryStatus.Active) throw new MemoryException("memory_not_active", "Essa memória não está vigente. Consulte memory_search novamente.");
            // An intention whose planned period has passed is still a plan, so it stays correctable.
            if (input.ValidFrom is null && input.ValidUntil is null && old.Mode != MemoryMode.Intended && (old.ValidFrom > now || old.ValidUntil <= now))
                throw new MemoryException("memory_not_current", "A memória observada está fora da validade atual; consulte e informe a nova validade antes de corrigi-la.");
            var names = await s.ListEntityNamesAsync(ct);
            var entityNames = names.Select(x => x.Entity).DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => e.CanonicalName);
            var owner = await claims.FindOwnerAsync(ct);
            bool IsOwnerRow(MemoryParticipant p) => owner is not null && p.EntityId == owner.Id;
            var oldRows = await claims.ParticipantsOfAsync(old.Id, ct);
            var ownerRows = oldRows.Where(IsOwnerRow).ToArray();
            var nonOwner = oldRows.Where(p => !IsOwnerRow(p)).ToArray();
            var before = PersonViews(nonOwner, entityNames);
            var newEntities = new List<MemoryEntity>();
            var added = new List<(MemoryEntity Entity, string? Role)>();
            List<MemoryParticipant> kept;
            List<MemoryParticipant> dropped;
            if (input.People is { } people)
            {
                var ambiguous = new List<MemoryEntity>();
                var chosen = new List<(MemoryClaimPerson Person, MemoryEntity? Entity)>();
                foreach (var person in people)
                {
                    if (person.EntityId is { } entityId)
                    {
                        var entity = await s.FindEntityAsync(entityId, ct);
                        var wanted = MemoryText.Normalize(person.Name, 200);
                        if (entity is null || entity.MergedIntoId is not null || entity.RetiredAt is not null || entity.IsOwner ||
                            (entity.NormalizedName != wanted && await s.FindAliasAsync(entityId, wanted, ct) is null))
                            throw new MemoryException("memory_entity_not_found", "Entidade não encontrada com esse nome.");
                        chosen.Add((person, entity));
                        continue;
                    }
                    var matches = MemoryClaimCorrection.Matching(names, person.Name);
                    // The owner's own rows are always kept: naming him again never makes a second person.
                    if (matches.Count == 0 && owner is not null && names.Any(x => x.Entity.Id == owner.Id && MemoryText.Normalize(x.Name, 200) == MemoryText.Normalize(person.Name, 200))) continue;
                    if (matches.Count > 1) ambiguous.AddRange(matches);
                    else chosen.Add((person, matches.FirstOrDefault()));
                }
                if (ambiguous.Count > 0)
                    return new MemoryClaimCorrectionResult("ambiguous", old, old, before, [], [], 0, 0, [], await CandidatesAsync(ambiguous, now, ct));
                kept = ownerRows.ToList();
                var fresh = new Dictionary<string, MemoryEntity>(StringComparer.Ordinal);
                foreach (var (person, existing) in chosen)
                {
                    var key = MemoryText.Normalize(person.Name, 200);
                    if (existing is null && !fresh.ContainsKey(key))
                    {
                        fresh[key] = new MemoryEntity(person.Name, null, now);
                        newEntities.Add(fresh[key]);
                    }
                    var entity = existing ?? fresh[key];
                    if (kept.Any(p => p.EntityId == entity.Id) || added.Any(a => a.Entity.Id == entity.Id)) continue;
                    var previous = nonOwner.FirstOrDefault(p => p.EntityId == entity.Id);
                    if (previous is null) { added.Add((entity, person.Role)); continue; }
                    // Naming someone is the owner's own word on who it is: a probable link stops being a guess.
                    if ((person.Role is null || person.Role == previous.Role) && previous.Link == MemoryParticipantLink.Resolved) kept.Add(previous);
                    else kept.Add(new MemoryParticipant(Guid.Empty, entity.Id, person.Role ?? previous.Role, previous.Mention, previous.Quote, previous.SupportMessageId, MemoryParticipantLink.Resolved, now));
                }
                var keptIds = kept.Select(p => p.EntityId).ToHashSet();
                dropped = nonOwner.Where(p => p.EntityId is not { } eid || !keptIds.Contains(eid)).ToList();
            }
            else
            {
                var homonyms = MemoryClaimCorrection.Homonyms(names, content);
                if (homonyms.Count > 0)
                    return new MemoryClaimCorrectionResult("ambiguous", old, old, before, [], [], 0, 0, [], await CandidatesAsync(homonyms, now, ct));
                bool NotOwner(MemoryEntity e) => owner is null || e.Id != owner.Id;
                var participantIds = nonOwner.Select(p => p.EntityId).OfType<Guid>().ToHashSet();
                var wasCited = MemoryClaimRetriever.UnambiguousMentions(names, old.Content).Where(NotOwner).ToArray();
                var nowCited = MemoryClaimRetriever.UnambiguousMentions(names, content).Where(NotOwner).ToArray();
                var removed = wasCited.Where(e => participantIds.Contains(e.Id) && nowCited.All(n => n.Id != e.Id)).Select(e => e.Id).ToHashSet();
                dropped = nonOwner.Where(p => p.EntityId is { } eid && removed.Contains(eid)).ToList();
                var pending = nonOwner.Where(p => p.EntityId is null && p.Link == MemoryParticipantLink.Pending).ToArray();
                var joined = nowCited.Where(e => wasCited.All(o => o.Id != e.Id) && !participantIds.Contains(e.Id)).ToArray();
                // A pending person is the one the owner means when a single new entity takes his place.
                if (joined.Length == 1 && pending.Length == 1) dropped.Add(pending[0]);
                foreach (var entity in joined) added.Add((entity, null));
                kept = ownerRows.Concat(nonOwner.Where(p => !dropped.Contains(p))).ToList();
            }
            var (rows, swaps) = MemoryClaimCorrection.Reconcile(kept, dropped, added, entityNames, now);
            MemoryEntity? reporter = null;
            if (input.ReportedBy is { } reportedBy)
            {
                var found = MemoryClaimCorrection.Matching(names, reportedBy);
                reporter = found.Count == 1 ? found[0] : null;
            }
            var oldAttributes = old.ToAttributes();
            // A plan that was ended is open again when the owner says it is a plan or gives it a new date.
            var reopened = old.Mode == MemoryMode.Intended && (input.Mode == MemoryMode.Intended || input.ValidFrom is not null || input.ValidUntil is not null) &&
                (await s.FindIntentionOutcomesAsync([old.Id], ct)).TryGetValue(old.Id, out var ending) && ending is not MemoryClaimEffect.Postpones;
            var validFrom = input.ValidFrom ?? old.ValidFrom;
            var validUntil = input.ValidUntil ?? (reopened || old.ValidUntil <= validFrom ? null : old.ValidUntil);
            // An expression said for other dates does not describe the new ones. The end of a fact leaves its expression as it was.
            var restated = input.TimeText is null && (validFrom != old.ValidFrom || old.Mode == MemoryMode.Intended && input.ValidUntil is not null && validUntil != old.ValidUntil);
            var attributes = new MemoryClaimAttributes(input.Mode ?? oldAttributes.Mode, input.Certainty ?? oldAttributes.Certainty,
                input.Basis ?? (input.ReportedBy is not null ? MemoryBasis.Reported : oldAttributes.Basis),
                input.ReportedBy is null ? oldAttributes.AttributedEntityId : reporter?.Id,
                input.ReportedBy is null ? oldAttributes.AttributedText : reporter is null ? input.ReportedBy.Trim() : null,
                input.Condition?.Trim() ?? oldAttributes.Condition, input.TimeText?.Trim() ?? (restated ? null : oldAttributes.TimeText),
                input.TimeText is null && !restated ? oldAttributes.TimePrecision
                    : restated && validUntil - validFrom == TimeSpan.FromDays(1) ? MemoryTimePrecision.Exact : MemoryTimePrecision.Unknown);
            var text = MemoryText.Clean(content, MemoryText.MaxContentLength);
            var changed = new List<string>();
            if (text != old.Content) changed.Add("content");
            if (PeopleKey(nonOwner) != PeopleKey(rows.Where(p => !IsOwnerRow(p)))) changed.Add("people");
            if (oldAttributes.Mode != attributes.Mode) changed.Add("mode");
            if (oldAttributes.Certainty != attributes.Certainty) changed.Add("certainty");
            if (oldAttributes.Basis != attributes.Basis) changed.Add("basis");
            if (oldAttributes.AttributedEntityId != attributes.AttributedEntityId || oldAttributes.AttributedText != attributes.AttributedText) changed.Add("attribution");
            if (oldAttributes.Condition != attributes.Condition) changed.Add("condition");
            if (oldAttributes.TimeText != attributes.TimeText) changed.Add("timeText");
            if (validFrom != old.ValidFrom) changed.Add("validFrom");
            if (validUntil != old.ValidUntil) changed.Add("validUntil");
            if (changed.Count == 0)
                return new MemoryClaimCorrectionResult("unchanged", old, old, before, before, [], 0, 0, [], []);
            var entityIds = rows.Where(p => p.EntityId is not null).Select(p => p.EntityId!.Value).Distinct().ToArray();
            if (!await claims.MayLearnFromSourceAsync(entityIds, now, ct))
                throw new MemoryException("memory_restricted", "Essa correção envolve alguém que a Aegis não pode aprender agora.");
            foreach (var entity in newEntities)
            {
                s.Add(entity);
                s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity, entity.Id, entity.Revision, MemoryProjectionOperation.Upsert, now));
            }
            var kind = input.Update ? MemorySupersessionKind.Revision : MemorySupersessionKind.Correction;
            var revision = await claims.ReviseCorrectionAsync(old.Id, kind, text, validFrom, validUntil, now, ct, attributes, rows, swaps);
            var next = revision.Record;
            if (!await s.HasEvidenceAsync(next.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                s.Add(new MemoryEvidence(next.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
            await s.ObserveAsync(context.ConversationId, [next], "memory_update", now, ct);
            var leaving = dropped.Where(p => p.EntityId is not null).Select(p => p.EntityId!.Value).ToArray();
            var mentions = dropped.Where(p => p.EntityId is null && p.NormalizedMention is not null).Select(p => p.NormalizedMention!).ToArray();
            var related = leaving.Length + mentions.Length == 0 ? Array.Empty<MemoryRecord>() : await claims.RelatedClaimsAsync(next.Id, leaving, mentions, 5, ct);
            if (related.Count > 0) await s.ObserveAsync(context.ConversationId, related, "memory_update", now, ct);
            if (activity is not null)
                await activity.RecordAsync(new(context.ConversationId, context.UserMessageId, MemoryActivityKind.Updated,
                    MemoryActivitySource.ExplicitTool, MemoryActivityTargetType.MemoryRecord, next.Id, now), ct);
            var afterNames = new Dictionary<Guid, string>(entityNames);
            foreach (var entity in newEntities) afterNames[entity.Id] = entity.CanonicalName;
            return new MemoryClaimCorrectionResult("corrected", old, next, before, PersonViews(rows.Where(p => !IsOwnerRow(p)), afterNames),
                changed, revision.RelationsKept, revision.RelationsDropped, related, []);
        }, ct);
        if (outcome.Status == "corrected") { metrics.MemorySuperseded.Add(1); metrics.MemoryProjectionJobsCreated.Add(2); }
        return outcome;
    }

    private async Task<IReadOnlyList<MemoryIdentityCandidate>> CandidatesAsync(IEnumerable<MemoryEntity> entities, DateTimeOffset now, CancellationToken ct)
    {
        var list = new List<MemoryIdentityCandidate>();
        foreach (var entity in entities.DistinctBy(e => e.Id))
        {
            var fact = (await claimStore!.ActiveClaimsForEntitiesAsync([entity.Id], now, 1, ct)).FirstOrDefault()?.Content;
            list.Add(new(entity.Id, entity.CanonicalName, entity.EntityType, fact is null ? null : fact[..Math.Min(fact.Length, 160)]));
        }
        return list;
    }

    private static IReadOnlyList<MemoryClaimPersonView> PersonViews(IEnumerable<MemoryParticipant> rows, IReadOnlyDictionary<Guid, string> names) =>
        rows.Select(p => new MemoryClaimPersonView(p.EntityId is { } id && names.TryGetValue(id, out var name) ? name : p.Mention ?? "", p.Link.ToString(), p.Role)).ToArray();

    private static string PeopleKey(IEnumerable<MemoryParticipant> rows) =>
        string.Join("\u001f", rows.Select(p => $"{p.EntityId}|{p.Role}|{p.Link}|{(p.EntityId is null ? p.NormalizedMention : "")}").Order(StringComparer.Ordinal));

    public async Task<MemoryRecord> UpdateAsync(Guid id, string content, DateTimeOffset? validFrom, DateTimeOffset? validUntil, ToolExecutionContext context, CancellationToken ct)
    {
        MemorySecretGuard.RejectIfSecret(content);
        var now = clock.GetUtcNow();
        var (record, superseded, created) = await store.WriteAsync(async s =>
        {
            if (!await s.WasObservedAsync(context.ConversationId, id, now, ct)) throw new MemoryException("memory_reference_required", "Consulte memory_search e escolha uma memória inequívoca e ainda válida.");
            var old = await s.FindRecordAsync(id, ct);
            if (old is null || old.Status != MemoryStatus.Active) throw new MemoryException("memory_not_active", "Essa memória não está vigente. Consulte memory_search novamente.");
            if (validFrom is null && validUntil is null && (old.ValidFrom > now || old.ValidUntil <= now))
                throw new MemoryException("memory_not_current", "A memória observada está fora da validade atual; consulte e informe a nova validade antes de corrigi-la.");
            if (ClaimsOn)
            {
                // A claim is revised as a claim: the new version keeps its participants, lineage and evidence (section 2.1).
                if (old.Content == content && validFrom is null && validUntil is null) return (old, false, false);
                var revised = await claimStore!.ReviseAsync(old.Id, MemorySupersessionKind.Correction, content,
                    validFrom ?? old.ValidFrom, validUntil ?? old.ValidUntil, now, ct);
                if (!await s.HasEvidenceAsync(revised.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                    s.Add(new MemoryEvidence(revised.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
                await s.ObserveAsync(context.ConversationId, [revised], "memory_update", now, ct);
                if (activity is not null)
                    await activity.RecordAsync(new(context.ConversationId, context.UserMessageId,
                        MemoryActivityKind.Updated, MemoryActivitySource.ExplicitTool,
                        MemoryActivityTargetType.MemoryRecord, revised.Id, now), ct);
                return (revised, true, false);
            }
            var candidate = new MemoryRecord(content, validFrom ?? old.ValidFrom, validUntil ?? old.ValidUntil, now);
            if (old.ContentHash == candidate.ContentHash)
            {
                if (old.ValidFrom != candidate.ValidFrom || old.ValidUntil != candidate.ValidUntil)
                    throw new MemoryException("memory_validity_conflict", "Alterar somente a validade de uma memória exige uma nova formulação do conteúdo nesta etapa.");
                if (!await s.HasEvidenceAsync(old.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                    s.Add(new MemoryEvidence(old.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
                return (old, false, false);
            }
            var existing = MemoryTemporal.Resolve(await s.FindActiveByHashAllAsync(candidate.ContentHash, ct),
                candidate, now, implicitCurrent: false).Existing;
            var replacement = existing ?? candidate;
            if (existing is null)
            {
                s.Add(replacement);
                s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord, replacement.Id, replacement.Revision, MemoryProjectionOperation.Upsert, now));
            }
            if (!await s.HasEvidenceAsync(replacement.Id, MemorySourceKind.ExplicitMemoryRequest, context.UserMessageId, ct))
                s.Add(new MemoryEvidence(replacement.Id, MemorySourceKind.ExplicitMemoryRequest, context.ConversationId, context.UserMessageId, now, now));
            old.Supersede(replacement.Id, now);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord, old.Id, old.Revision, MemoryProjectionOperation.Delete, now));
            foreach (var relation in await s.FindRelationsExclusivelySupportedByMemoryAsync(old.Id, now, ct))
                if (relation.Forget(now)) s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph,
                    MemoryAggregateType.MemoryRelation, relation.Id, relation.Revision, MemoryProjectionOperation.Delete, now));
            await s.ObserveAsync(context.ConversationId, [replacement], "memory_update", now, ct);
            if (activity is not null)
                await activity.RecordAsync(new(context.ConversationId, context.UserMessageId,
                    MemoryActivityKind.Updated, MemoryActivitySource.ExplicitTool,
                    MemoryActivityTargetType.MemoryRecord, replacement.Id, now), ct);
            return (replacement, true, existing is null);
        }, ct);
        if (superseded) { metrics.MemorySuperseded.Add(1); metrics.MemoryProjectionJobsCreated.Add(created ? 2 : 1); }
        if (created) metrics.MemoryCreated.Add(1);
        return record;
    }

    public async Task<MemoryRecord> ForgetAsync(Guid id, ToolExecutionContext context, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (record, changed) = await store.WriteAsync(async s =>
        {
            if (!await s.WasObservedAsync(context.ConversationId, id, now, ct)) throw new MemoryException("memory_reference_required", "Consulte memory_search e escolha uma memória inequívoca e ainda válida.");
            var found = await s.FindRecordAsync(id, ct) ?? throw new MemoryException("memory_not_found", "Memória não encontrada.");
            bool didChange;
            if (ClaimsOn)
            {
                // Section 8: every version, quote and context copy loses its text in this transaction, and the forget limit is set.
                didChange = found.Status == MemoryStatus.Active || found.Content.Length > 0;
                await claimStore!.EraseLineageAsync(found.Id, MemoryForgetReason.OwnerRequest, now, ct);
            }
            else
            {
                didChange = found.Forget(now);
                if (didChange) s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord, found.Id, found.Revision, MemoryProjectionOperation.Delete, now));
                if (didChange)
                    foreach (var relation in await s.FindRelationsExclusivelySupportedByMemoryAsync(found.Id, now, ct))
                        if (relation.Forget(now)) s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph,
                            MemoryAggregateType.MemoryRelation, relation.Id, relation.Revision, MemoryProjectionOperation.Delete, now));
            }
            await s.SuppressExtractionForMessageAsync(context.UserMessageId, now, ct);
            // Held speech is released by a later positive turn, so the forget must also stop the earlier unprocessed speech.
            if (automatic?.ClaimsEnabled == true) await s.SuppressUnprocessedExtractionsUntilAsync(now, now, ct);
            if (didChange && activity is not null)
                await activity.RecordAsync(new(context.ConversationId, context.UserMessageId,
                    MemoryActivityKind.Deleted, MemoryActivitySource.ExplicitTool,
                    MemoryActivityTargetType.MemoryRecord, found.Id, now), ct);
            return (found, didChange);
        }, ct);
        if (changed) { metrics.MemoryForgotten.Add(1); metrics.MemoryProjectionJobsCreated.Add(1); }
        return record;
    }

    public Task<IReadOnlyList<MemoryEntity>> FindEntitiesByNameAsync(string name, CancellationToken ct) =>
        ClaimsOn ? claimStore!.FindEntitiesByNameAsync(name, ct) : throw new MemoryException("claims_disabled", "Indisponível nesta configuração.");

    public Task<MemoryEntity?> FindEntityAsync(Guid id, CancellationToken ct) => store.FindEntityAsync(id, ct);

    public Task<MemoryForgetReach> MeasureForgetReachAsync(Guid entityId, CancellationToken ct) => claimStore!.MeasureForgetReachAsync(entityId, ct);

    // Section 8: one transaction erases the entity's claims, links and message copies, records the limit, and stops pending extraction.
    public async Task<int> ForgetEntityAsync(Guid entityId, ToolExecutionContext context, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var erased = await store.WriteAsync(async s =>
        {
            var claimIds = await claimStore!.EraseEntityAsync(entityId, now, ct);
            await s.SuppressExtractionForMessageAsync(context.UserMessageId, now, ct);
            await s.SuppressUnprocessedExtractionsUntilAsync(now, now, ct);
            if (activity is not null)
                foreach (var id in claimIds)
                    await activity.RecordAsync(new(context.ConversationId, context.UserMessageId, MemoryActivityKind.Deleted,
                        MemoryActivitySource.ExplicitTool, MemoryActivityTargetType.MemoryRecord, id, now), ct);
            return claimIds.Count;
        }, ct);
        if (erased > 0) { metrics.MemoryForgotten.Add(erased); metrics.MemoryProjectionJobsCreated.Add(erased); }
        return erased;
    }

    public Task RestrictEntityAsync(MemoryRestrictionKind kind, Guid entityId, CancellationToken ct) =>
        store.WriteAsync(async _ => { await claimStore!.SetRestrictionAsync(kind, entityId, clock.GetUtcNow(), ct); return 0; }, ct);

    public Task<int> LiftEntityRestrictionsAsync(Guid entityId, CancellationToken ct) =>
        store.WriteAsync(async _ => await claimStore!.LiftRestrictionsAsync(entityId, ct), ct);

    public Task<IReadOnlySet<Guid>> FindContextExcludedAsync(IReadOnlyList<Guid> messageIds, CancellationToken ct) =>
        store.FindContextExcludedAsync(messageIds, ct);

    // Claims shown by memory_search are observed, so memory_update and memory_forget may name them (as for the legacy path).
    public async Task ObserveClaimsAsync(ToolExecutionContext context, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        var now = clock.GetUtcNow();
        var records = await store.LoadAnyByIdsAsync(ids, ct);
        if (records.Count > 0) await store.ObserveAsync(context.ConversationId, records, "memory_search", now, ct);
    }

    public async Task<MemoryRecord> CloseRecordValidityAsync(Guid id, DateTimeOffset at, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await store.WriteAsync(async s =>
        {
            var record = await s.FindRecordAsync(id, ct) ?? throw new MemoryException("memory_not_found", "Memória não encontrada.");
            if (record.CloseValidity(at, now))
            {
                s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord,
                    record.Id, record.Revision, MemoryProjectionOperation.Upsert, now));
                foreach (var relation in await s.FindRelationsExclusivelySupportedByMemoryAsync(record.Id, at, ct))
                    if (relation.ValidFrom is null || relation.ValidFrom < at)
                        if (relation.ValidUntil is null || relation.ValidUntil > at)
                            if (relation.CloseValidity(at, now)) s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph,
                                MemoryAggregateType.MemoryRelation, relation.Id, relation.Revision, MemoryProjectionOperation.Upsert, now));
            }
            return record;
        }, ct);
    }

    // Internal canonical graph operations; there are no public graph tools.
    public async Task<MemoryEntity> CreateEntityAsync(string name, string? type, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var entity = new MemoryEntity(name, type, now);
        await store.WriteAsync(s => { s.Add(entity); s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity, entity.Id, entity.Revision, MemoryProjectionOperation.Upsert, now)); return Task.FromResult(0); }, ct);
        metrics.MemoryProjectionJobsCreated.Add(1); return entity;
    }
    public async Task<MemoryEntityAlias> AddAliasAsync(Guid entityId, string alias, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var candidate = new MemoryEntityAlias(entityId, alias, now);
        var (result, created) = await store.WriteAsync(async s =>
        {
            var entity = await s.FindEntityAsync(entityId, ct) ?? throw new MemoryException("memory_entity_not_found", "Entidade não encontrada.");
            var existing = await s.FindAliasAsync(entityId, candidate.NormalizedAlias, ct);
            if (existing is not null) return (existing, false);
            s.Add(candidate); entity.AliasChanged(now);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity, entity.Id, entity.Revision, MemoryProjectionOperation.Upsert, now));
            return (candidate, true);
        }, ct);
        if (created) metrics.MemoryProjectionJobsCreated.Add(1); return result;
    }
    public async Task<MemoryRelation> CreateRelationAsync(Guid subjectId, string predicate, Guid objectId, DateTimeOffset? validFrom, DateTimeOffset? validUntil, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var candidate = new MemoryRelation(subjectId, predicate, objectId, validFrom, validUntil, now);
        var (relation, created) = await store.WriteAsync(async s =>
        {
            if (await s.FindEntityAsync(subjectId, ct) is null || await s.FindEntityAsync(objectId, ct) is null) throw new MemoryException("memory_entity_not_found", "Entidade não encontrada.");
            var existing = FindExactOrRejectOverlap(await s.FindActiveRelationsAsync(subjectId, candidate.Predicate, objectId, ct), candidate);
            if (existing is not null) return (existing, false);
            s.Add(candidate);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryRelation, candidate.Id, candidate.Revision, MemoryProjectionOperation.Upsert, now));
            return (candidate, true);
        }, ct);
        if (created) metrics.MemoryProjectionJobsCreated.Add(1); return relation;
    }

    public async Task<MemoryRelation> SupersedeRelationAsync(Guid relationId, Guid subjectId, string predicate, Guid objectId,
        DateTimeOffset? validFrom, DateTimeOffset? validUntil, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var candidate = new MemoryRelation(subjectId, predicate, objectId, validFrom, validUntil, now);
        var (replacement, changed, created) = await store.WriteAsync(async s =>
        {
            var old = await s.FindRelationAsync(relationId, ct) ?? throw new MemoryException("memory_relation_not_found", "Relação não encontrada.");
            if (old.Status != MemoryStatus.Active) throw new MemoryException("memory_relation_not_active", "Relação não está vigente.");
            if (old.SubjectEntityId == candidate.SubjectEntityId && old.Predicate == candidate.Predicate &&
                old.ObjectEntityId == candidate.ObjectEntityId && old.ValidFrom == candidate.ValidFrom && old.ValidUntil == candidate.ValidUntil)
                return (old, false, false);
            if (await s.FindEntityAsync(subjectId, ct) is null || await s.FindEntityAsync(objectId, ct) is null)
                throw new MemoryException("memory_entity_not_found", "Entidade não encontrada.");
            var others = (await s.FindActiveRelationsAsync(subjectId, candidate.Predicate, objectId, ct))
                .Where(x => x.Id != old.Id).ToArray();
            var existing = FindExactOrRejectOverlap(others, candidate);
            var current = existing ?? candidate;
            if (existing is null)
            {
                s.Add(current);
                s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryRelation,
                    current.Id, current.Revision, MemoryProjectionOperation.Upsert, now));
            }
            old.Supersede(current.Id, now);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryRelation,
                old.Id, old.Revision, MemoryProjectionOperation.Delete, now));
            return (current, true, existing is null);
        }, ct);
        if (changed) metrics.MemoryProjectionJobsCreated.Add(created ? 2 : 1);
        return replacement;
    }

    public async Task<MemoryRelation> ForgetRelationAsync(Guid relationId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (relation, changed) = await store.WriteAsync(async s =>
        {
            var found = await s.FindRelationAsync(relationId, ct) ?? throw new MemoryException("memory_relation_not_found", "Relação não encontrada.");
            var changed = found.Forget(now);
            if (changed) s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryRelation,
                found.Id, found.Revision, MemoryProjectionOperation.Delete, now));
            return (found, changed);
        }, ct);
        if (changed) metrics.MemoryProjectionJobsCreated.Add(1);
        return relation;
    }

    public async Task<MemoryRelation> CloseRelationValidityAsync(Guid relationId, DateTimeOffset at, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await store.WriteAsync(async s =>
        {
            var relation = await s.FindRelationAsync(relationId, ct) ?? throw new MemoryException("memory_relation_not_found", "Relação não encontrada.");
            if (relation.CloseValidity(at, now))
                s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryRelation,
                    relation.Id, relation.Revision, MemoryProjectionOperation.Upsert, now));
            return relation;
        }, ct);
    }

    public async Task<MemoryEntity> RetireEntityAsync(Guid entityId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (entity, changed) = await store.WriteAsync(async s =>
        {
            var found = await s.FindEntityAsync(entityId, ct) ?? throw new MemoryException("memory_entity_not_found", "Entidade não encontrada.");
            if (found.RetiredAt is not null) return (found, false);
            found.Retire(now);
            s.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity,
                found.Id, found.Revision, MemoryProjectionOperation.Upsert, now));
            return (found, true);
        }, ct);
        if (changed) metrics.MemoryProjectionJobsCreated.Add(1);
        return entity;
    }

    private static MemoryRelation? FindExactOrRejectOverlap(IEnumerable<MemoryRelation> active, MemoryRelation candidate)
    {
        MemoryRelation? exact = null;
        foreach (var relation in active)
        {
            if (relation.ValidFrom == candidate.ValidFrom && relation.ValidUntil == candidate.ValidUntil)
            {
                exact = relation;
                continue;
            }
            if ((relation.ValidUntil is null || candidate.ValidFrom is null || relation.ValidUntil > candidate.ValidFrom) &&
                (candidate.ValidUntil is null || relation.ValidFrom is null || candidate.ValidUntil > relation.ValidFrom))
                throw new MemoryException("memory_relation_overlap", "Já existe uma relação Active com intervalo sobreposto.");
        }
        return exact;
    }
    public async Task SupportRelationAsync(Guid relationId, Guid memoryId, CancellationToken ct)
    {
        await store.WriteAsync(async s =>
        {
            if (await s.FindRecordAsync(memoryId, ct) is null || await s.HasRelationEvidenceAsync(relationId, memoryId, ct)) return 0;
            s.Add(new MemoryRelationEvidence(relationId, memoryId, clock.GetUtcNow())); return 0;
        }, ct);
    }
}

public sealed class MemoryException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
