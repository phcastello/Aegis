// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Raw, already filtered rows for the memory map: only Active memories, relations with an Active
// supporting memory, and entities that are not retired. Caps are applied by the builder.
public sealed record MemoryMapSource(
    IReadOnlyList<MemoryEntity> Entities,
    IReadOnlyList<MemoryEntityAlias> Aliases,
    IReadOnlyList<MemoryRelation> Relations,
    IReadOnlyList<MemoryRelationEvidence> Evidence,
    IReadOnlyList<MemoryRecord> Memories,
    IReadOnlyList<MemoryParticipant> Participants,
    // First day each active claim was told: the earliest ObservedAt of its evidence. Missing when it has no evidence.
    IReadOnlyDictionary<Guid, DateTimeOffset>? FirstTold = null,
    // Effect that ended each intention (IntentionOutcomesAsync). Missing for an open plan.
    IReadOnlyDictionary<Guid, MemoryClaimEffect>? Outcomes = null);
// What the search needs: every live entity (names, aliases, merge links) and the active claims holding the text.
public sealed record MemoryMapSearchSource(IReadOnlyList<MemoryEntity> Entities, IReadOnlyList<MemoryEntityAlias> Aliases,
    IReadOnlyList<MemoryRecord> Memories, IReadOnlyList<MemoryParticipant> Participants,
    IReadOnlyDictionary<Guid, MemoryClaimEffect>? Outcomes = null);
// TotalFacts and TotalLinks are the real totals before any cut; Nodes are never cut, only Facts and Links are.
public sealed record MemoryMapResponse(DateTimeOffset GeneratedAt, bool Truncated,
    IReadOnlyList<MemoryMapNode> Nodes, IReadOnlyList<MemoryMapLink> Links, IReadOnlyList<MemoryMapFact> Unlinked,
    IReadOnlyList<MemoryMapGroup> Groups, bool HasOwner, int TotalFacts = 0, int TotalLinks = 0);
// Facts and links of one entity, uncut up to MaxDetail; loaded on demand when the map had to cut them.
public sealed record MemoryMapEntityDetail(Guid Id, IReadOnlyList<MemoryMapFact> Facts, IReadOnlyList<MemoryMapFact> Mentions,
    IReadOnlyList<MemoryMapLink> Links, bool Truncated);
public sealed record MemoryMapSearchFact(MemoryMapFact Fact, IReadOnlyList<Guid> Entities);
// Entities whose name or alias holds the text, and claims whose text holds it with the entities they are about.
public sealed record MemoryMapSearchResult(IReadOnlyList<Guid> Entities, IReadOnlyList<MemoryMapSearchFact> Facts);
// Key is stable: "e:<entity id>", "b:<bond kind>", "t:<type>". Members are node ids, each listed once per group.
public sealed record MemoryMapGroup(string Key, string Kind, Guid? EntityId, string Label, IReadOnlyList<Guid> Members, bool Featured = false);
// Group = key of the primary group (where the star sits), null when it sits in the families.
// FactCount and LinkCount are the real totals of the entity; Facts and the links drawn may be fewer.
public sealed record MemoryMapNode(Guid Id, string Name, IReadOnlyList<string> Aliases, string? Kind, bool IsOwner,
    DateTimeOffset CreatedAt, IReadOnlyList<MemoryMapFact> Facts, IReadOnlyList<MemoryMapFact> Mentions, string? Group = null,
    int FactCount = 0, int LinkCount = 0);
public sealed record MemoryMapLink(Guid Id, Guid From, Guid To, string Label, bool Ended,
    DateTimeOffset? ValidFrom, DateTimeOffset? ValidUntil, DateTimeOffset CreatedAt, string? Certainty,
    IReadOnlyList<Guid> Facts);
// CreatedAt is the last time it was told; FirstToldAt the first (earliest evidence), null when there is none. TimeText and TimePrecision say when it happened; Ended marks a fact that stopped being true.
public sealed record MemoryMapFact(Guid Id, string Text, DateTimeOffset CreatedAt, DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidUntil, string? SaidBy, string? Certainty, bool Ended = false, string? TimeText = null, string? TimePrecision = null,
    DateTimeOffset? FirstToldAt = null,
    // Mode: "actual" | "intended" | null (legacy). When: ready phrase for the card. For an intention, TimeText, ValidFrom and ValidUntil
    // are null here, so an older app that reads "Aconteceu:" from them stops misreading the plan.
    string? Mode = null, string? When = null);
