// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Claim operations used inside IMemoryStore.WriteAsync (the write lock and transaction are owned by the caller).
public interface IMemoryClaimStore
{
    Task<MemoryEntity?> FindOwnerAsync(CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> ActiveClaimsForEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> ActiveClaimsForEntitiesAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset now, int limit, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> OpenIntentionsAsync(IReadOnlyList<Guid> entityIds, DateTimeOffset now, int limit, CancellationToken ct);
    Task<DateTimeOffset?> LatestStatementAsync(Guid claimId, CancellationToken ct);
    Task<MemoryEntity?> FindEntityFromMessageAsync(string normalizedName, string? entityType, Guid messageId, CancellationToken ct);
    Task<MemoryRecord?> FindActiveByClaimIdentityAsync(string hash, CancellationToken ct);
    Task<bool> MayLearnFromSourceAsync(IReadOnlyList<Guid> participantIds, DateTimeOffset sourceCreatedAt, CancellationToken ct);
    Task<bool> IsContextExcludedAsync(Guid messageId, CancellationToken ct);
    // Section 8: forgetting and restrictions by entity.
    Task<IReadOnlyList<MemoryEntity>> FindEntitiesByNameAsync(string name, CancellationToken ct);
    Task<MemoryForgetReach> MeasureForgetReachAsync(Guid entityId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> EraseEntityAsync(Guid entityId, DateTimeOffset now, CancellationToken ct);
    Task SetRestrictionAsync(MemoryRestrictionKind kind, Guid entityId, DateTimeOffset now, CancellationToken ct);
    Task<int> LiftRestrictionsAsync(Guid entityId, CancellationToken ct);
    Task<MemoryRecord> CreateClaimAsync(MemoryRecord claim, IReadOnlyList<MemoryParticipant> participants, DateTimeOffset now, CancellationToken ct);
    Task<MemoryRecord> ReviseAsync(Guid recordId, MemorySupersessionKind kind, string? content,
        DateTimeOffset? validFrom, DateTimeOffset? validUntil, DateTimeOffset now, CancellationToken ct,
        MemoryClaimAttributes? attributes = null, IReadOnlyList<MemoryParticipant>? participants = null);
    Task ConfirmByOwnerAsync(Guid claimId, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MemoryParticipant>> FindPendingByMentionAsync(string mention, CancellationToken ct);
    // conversationId null: any conversation. Contextual references pass their own conversation only.
    Task<int> LinkPendingNameAsync(string name, Guid entityId, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MemoryRecord>> ConversationClaimsAsync(Guid conversationId, DateTimeOffset until, int limit, CancellationToken ct);
    Task<IReadOnlyList<(Guid MessageId, Guid EntityId)>> MessageEntitiesAsync(IReadOnlyList<Guid> messageIds, CancellationToken ct);
    Task AddEffectAsync(Guid sourceClaimId, Guid targetClaimId, MemoryClaimEffect effect, DateTimeOffset now, CancellationToken ct);
    Task EraseLineageAsync(Guid recordId, MemoryForgetReason reason, DateTimeOffset now, CancellationToken ct);
    Task<bool> AddRelationAsync(Guid subjectId, string predicate, Guid objectId, DateTimeOffset? validFrom,
        DateTimeOffset? validUntil, Guid claimId, DateTimeOffset now, CancellationToken ct);
    // memory_update correction: like ReviseAsync, and it reports how many relations of the old version were kept.
    Task<MemoryClaimRevision> ReviseCorrectionAsync(Guid recordId, MemorySupersessionKind kind, string? content,
        DateTimeOffset? validFrom, DateTimeOffset? validUntil, DateTimeOffset now, CancellationToken ct,
        MemoryClaimAttributes? attributes = null, IReadOnlyList<MemoryParticipant>? participants = null, IReadOnlyList<MemoryClaimSwap>? swaps = null);
    Task<IReadOnlyList<MemoryParticipant>> ParticipantsOfAsync(Guid claimId, CancellationToken ct);
    // Active claims born from the same messages as the claim that still hold one of the entities or a pending mention.
    Task<IReadOnlyList<MemoryRecord>> RelatedClaimsAsync(Guid claimId, IReadOnlyList<Guid> entityIds, IReadOnlyList<string> mentions, int limit, CancellationToken ct);
    // The owner corrected away a reading of this message that said the same text, or that was about one of these entities.
    Task<bool> WasCorrectedAwayAsync(string normalizedContentHash, IReadOnlyList<Guid> entityIds, Guid messageId, CancellationToken ct);
}

// What forgetting an entity would take: its active claims (every version goes with them), the links, and how many claims other people share.
public sealed record MemoryForgetReach(IReadOnlyList<Guid> ClaimIds, IReadOnlyList<Guid> RelationIds, int Shared)
{
    // Binds a confirmation to this exact set: any change in claims or links changes the hash.
    public string SetHash(Guid entityId) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(entityId + "|" + string.Join(",", ClaimIds.Order()) + "|" + string.Join(",", RelationIds.Order()))));
}
