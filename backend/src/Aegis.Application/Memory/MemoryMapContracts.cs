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
    IReadOnlyList<MemoryParticipant> Participants);
public sealed record MemoryMapResponse(DateTimeOffset GeneratedAt, bool Truncated,
    IReadOnlyList<MemoryMapNode> Nodes, IReadOnlyList<MemoryMapLink> Links, IReadOnlyList<MemoryMapFact> Unlinked,
    IReadOnlyList<MemoryMapGroup> Groups, bool HasOwner);
// Key is stable: "e:<entity id>", "b:<bond kind>", "t:<type>". Members are node ids, each listed once per group.
public sealed record MemoryMapGroup(string Key, string Kind, Guid? EntityId, string Label, IReadOnlyList<Guid> Members, bool Featured = false);
// Group = key of the primary group (where the star sits), null when it sits in the families.
public sealed record MemoryMapNode(Guid Id, string Name, IReadOnlyList<string> Aliases, string? Kind, bool IsOwner,
    DateTimeOffset CreatedAt, IReadOnlyList<MemoryMapFact> Facts, IReadOnlyList<MemoryMapFact> Mentions, string? Group = null);
public sealed record MemoryMapLink(Guid Id, Guid From, Guid To, string Label, bool Ended,
    DateTimeOffset? ValidFrom, DateTimeOffset? ValidUntil, DateTimeOffset CreatedAt, string? Certainty,
    IReadOnlyList<Guid> Facts);
// CreatedAt is the last time it was told. TimeText and TimePrecision say when it happened; Ended marks a fact that stopped being true.
public sealed record MemoryMapFact(Guid Id, string Text, DateTimeOffset CreatedAt, DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidUntil, string? SaidBy, string? Certainty, bool Ended = false, string? TimeText = null, string? TimePrecision = null);
