// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

public interface IMemoryStore
{
    Task<T> WriteAsync<T>(Func<IMemoryStore, Task<T>> action, CancellationToken ct);
    Task<MemoryRecord?> FindActiveByHashAsync(string hash, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> FindActiveByHashAllAsync(string hash, CancellationToken ct);
    Task<MemoryRecord?> FindRecordAsync(Guid id, CancellationToken ct);
    Task<bool> HasEvidenceAsync(Guid memoryId, MemorySourceKind kind, Guid? messageId, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> SearchAsync(string query, int limit, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> SearchHistoricalAsync(string query, int limit, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> FindClaimsForEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset validAt,
        DateTimeOffset? knownAt, int limit, CancellationToken ct, bool withEnded = false);
    // Entities (with everything merged into them) the owner asked not to hear about by themselves.
    Task<IReadOnlySet<Guid>> FindDoNotMentionEntitiesAsync(CancellationToken ct);
    Task<IReadOnlyList<(Guid ClaimId, Guid EntityId)>> FindClaimParticipantEntitiesAsync(IReadOnlyList<Guid> claimIds, CancellationToken ct);
    Task<IReadOnlySet<Guid>> FindClaimsWithProbableParticipantsAsync(IReadOnlyList<Guid> claimIds, CancellationToken ct);
    // Effect that ended each intention (by its lineage, whatever version the link points to); an open one is absent.
    // Postpones is returned only when nothing ended it. Time passing never ends an intention.
    Task<IReadOnlyDictionary<Guid, MemoryClaimEffect>> FindIntentionOutcomesAsync(IReadOnlyList<Guid> claimIds, CancellationToken ct);
    Task<IReadOnlySet<Guid>> FindRelationClaimIdsAsync(IReadOnlyList<Guid> entityIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    Task<IReadOnlyList<MemoryRecord>> LoadActiveByIdsAsync(IReadOnlyList<Guid> ids, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> LoadHistoricalByIdsAsync(IReadOnlyList<Guid> ids,
        DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> LoadAnyByIdsAsync(IReadOnlyList<Guid> ids, CancellationToken ct);
    Task<IReadOnlySet<Guid>> FindContextExcludedAsync(IReadOnlyList<Guid> messageIds, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> LoadRecentConversationMemoriesAsync(Guid conversationId,
        IReadOnlyList<Guid> messageIds, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> FindSupersededByReplacementIdsAsync(IReadOnlyList<Guid> ids,
        int limit, CancellationToken ct);
    void Add(MemoryRecord record);
    void Add(MemoryEvidence evidence);
    void Add(MemoryEntity entity);
    void Add(MemoryEntityAlias alias);
    void Add(MemoryRelation relation);
    void Add(MemoryRelationEvidence evidence);
    void Add(MemoryProjectionJob job);
    Task<bool> WasObservedAsync(Guid conversationId, Guid memoryId, DateTimeOffset now, CancellationToken ct);
    Task ObserveAsync(Guid conversationId, IReadOnlyList<MemoryRecord> records, string sourceTool, DateTimeOffset now, CancellationToken ct);
    Task<string?> GetContextAsync(Guid conversationId, DateTimeOffset now, CancellationToken ct);
    Task<MemoryObservedContextResult> GetContextResultAsync(Guid conversationId, DateTimeOffset now, CancellationToken ct);
    Task<MemoryEntity?> FindEntityAsync(Guid id, CancellationToken ct);
    Task<MemoryEntityAlias?> FindAliasAsync(Guid entityId, string normalizedAlias, CancellationToken ct);
    Task<IReadOnlyList<MemoryRelation>> FindActiveRelationsAsync(Guid subjectId, string predicate, Guid objectId, CancellationToken ct);
    Task<MemoryRelation?> FindRelationAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<MemoryEntity>> FindCanonicalEntitiesAsync(string normalizedName, CancellationToken ct);
    Task<IReadOnlyList<MemoryEntity>> FindAliasedEntitiesAsync(string normalizedAlias, CancellationToken ct);
    Task<bool> HasRelationEvidenceAsync(Guid relationId, Guid memoryId, CancellationToken ct);
    Task<bool> SourceIsAvailableAsync(MemoryExtractionSource source, CancellationToken ct);
    Task SuppressExtractionForMessageAsync(Guid? messageId, DateTimeOffset now, CancellationToken ct);
    Task SuppressUnprocessedExtractionsUntilAsync(DateTimeOffset limit, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<(MemoryEntity Entity, string Name)>> ListEntityNamesAsync(CancellationToken ct);
    Task<IReadOnlyList<MemoryRelationContext>> FindRelationsByMemoryAsync(IReadOnlyList<Guid> memoryIds, DateTimeOffset asOf, int limit, CancellationToken ct);
    Task<IReadOnlyList<MemoryRelationContext>> FindRelationsByEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset asOf, int limit, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> FindSupportingMemoriesAsync(IReadOnlyList<Guid> relationIds, DateTimeOffset asOf, int limit, CancellationToken ct);
    Task<IReadOnlyList<string>> ListPredicatesAsync(int limit, CancellationToken ct);
    Task<IReadOnlyList<MemoryRelation>> FindRelationsExclusivelySupportedByMemoryAsync(Guid memoryId, DateTimeOffset at, CancellationToken ct);
    Task<IReadOnlySet<Guid>> FindRelationsWithoutValidSupportAsync(IReadOnlyList<Guid> relationIds, DateTimeOffset at, CancellationToken ct);
    Task<MemoryMapSource> LoadMapSourceAsync(CancellationToken ct);
    Task<MemoryMapSource> LoadFullMapSourceAsync(CancellationToken ct);
    Task<MemoryMapSearchSource> SearchMapAsync(string query, int limit, CancellationToken ct);
}
