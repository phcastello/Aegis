// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Read-only view of the memory graph for the map screen. Only Active content leaves the server.
public sealed class MemoryMapService(IMemoryStore store, TimeProvider clock)
{
    public const int MaxNodes = 1000;
    public const int MaxLinks = 3000;
    public const int MaxFacts = 5000;

    private static readonly Regex WordPattern = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);

    public async Task<MemoryMapResponse> GetAsync(CancellationToken ct) =>
        Build(await store.LoadMapSourceAsync(ct), clock.GetUtcNow());

    public static MemoryMapResponse Build(MemoryMapSource source, DateTimeOffset now)
    {
        var truncated = false;
        // The store already filters; these checks keep forgotten or superseded content out even if it is passed in.
        var memories = source.Memories.Where(m => m.Status == MemoryStatus.Active)
            .OrderByDescending(m => m.CreatedAt).ThenBy(m => m.Id).ToArray();
        if (memories.Length > MaxFacts) { memories = memories.Take(MaxFacts).ToArray(); truncated = true; }
        var memoryById = memories.ToDictionary(m => m.Id);
        var memoryIndex = memories.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var entities = source.Entities.Where(e => e.RetiredAt is null).ToDictionary(e => e.Id);
        var aliases = source.Aliases.GroupBy(a => a.EntityId)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Alias).ToArray());
        var evidence = source.Evidence.Where(v => memoryById.ContainsKey(v.MemoryId))
            .GroupBy(v => v.RelationId).ToDictionary(g => g.Key, g => g.Select(v => v.MemoryId).ToArray());

        // Links keep the store's most-recent-first order. A link that would push the node count over the cap is dropped.
        var nodeOrder = new List<Guid>();
        var nodeSet = new HashSet<Guid>();
        var links = new List<MemoryRelation>();
        foreach (var relation in source.Relations)
        {
            // A link without an active supporting memory would show content that was forgotten or superseded.
            if (relation.Status != MemoryStatus.Active || !evidence.ContainsKey(relation.Id) ||
                !entities.ContainsKey(relation.SubjectEntityId) || !entities.ContainsKey(relation.ObjectEntityId)) continue;
            if (links.Count == MaxLinks) { truncated = true; break; }
            var missing = new[] { relation.SubjectEntityId, relation.ObjectEntityId }.Distinct()
                .Where(id => !nodeSet.Contains(id)).ToArray();
            if (nodeSet.Count + missing.Length > MaxNodes) { truncated = true; continue; }
            foreach (var id in missing) { nodeSet.Add(id); nodeOrder.Add(id); }
            links.Add(relation);
        }

        var factsByNode = nodeOrder.ToDictionary(id => id, _ => new HashSet<Guid>());
        var mapLinks = new List<MemoryMapLink>(links.Count);
        foreach (var relation in links)
        {
            var supporting = (evidence.GetValueOrDefault(relation.Id) ?? Array.Empty<Guid>()).OrderBy(id => memoryIndex[id]).ToArray();
            factsByNode[relation.SubjectEntityId].UnionWith(supporting);
            factsByNode[relation.ObjectEntityId].UnionWith(supporting);
            var ended = relation.ValidUntil is { } until && until <= now;
            mapLinks.Add(new(relation.Id, relation.SubjectEntityId, relation.ObjectEntityId, relation.Predicate, ended,
                relation.ValidFrom, relation.ValidUntil, relation.CreatedAt, null, supporting));
        }

        // Mentions: whole-word, accent- and case-insensitive matches of a name that only one entity carries.
        var nameOwners = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var entity in entities.Values)
            foreach (var name in new[] { entity.CanonicalName }.Concat(aliases.GetValueOrDefault(entity.Id) ?? Array.Empty<string>()))
            {
                var key = string.Join(' ', Words(name));
                if (key.Length == 0) continue;
                if (!nameOwners.TryGetValue(key, out var owners)) nameOwners[key] = owners = new HashSet<Guid>();
                owners.Add(entity.Id);
            }
        var nameToEntity = nameOwners.Where(x => x.Value.Count == 1).ToDictionary(x => x.Key, x => x.Value.Single());
        var maxWords = nameToEntity.Keys.Select(k => k.Count(c => c == ' ') + 1).DefaultIfEmpty(0).Max();
        var ownerIds = entities.Values.Where(e => MemoryHybridRetriever.IsPersonalHub(e.CanonicalName))
            .Select(e => e.Id).ToHashSet();
        var mentionsByEntity = new Dictionary<Guid, List<MemoryRecord>>();
        foreach (var memory in memories)
        {
            var words = Words(memory.Content);
            var found = new HashSet<Guid>();
            for (var start = 0; start < words.Length; start++)
                for (var length = 1; length <= Math.Min(maxWords, words.Length - start); length++)
                    if (nameToEntity.TryGetValue(string.Join(' ', words, start, length), out var id) && !ownerIds.Contains(id))
                        found.Add(id);
            foreach (var id in found)
            {
                if (!mentionsByEntity.TryGetValue(id, out var list)) mentionsByEntity[id] = list = new List<MemoryRecord>();
                list.Add(memory);
            }
        }

        // Nodes: linked entities first, then entities that are only mentioned. Each keeps only what it shows.
        var nodes = new List<MemoryMapNode>();
        var shown = new HashSet<Guid>();
        foreach (var id in nodeOrder)
            nodes.Add(BuildNode(entities[id], aliases, factsByNode[id], mentionsByEntity, memoryById, shown));
        var mentionOnly = mentionsByEntity.Keys.Where(id => !nodeSet.Contains(id))
            .OrderByDescending(id => entities[id].CreatedAt).ToArray();
        foreach (var id in mentionOnly)
        {
            if (nodes.Count == MaxNodes) { truncated = true; break; }
            nodes.Add(BuildNode(entities[id], aliases, new HashSet<Guid>(), mentionsByEntity, memoryById, shown));
        }

        var unlinked = memories.Where(m => !shown.Contains(m.Id)).Select(ToFact).ToArray();
        return new(now, truncated, nodes, mapLinks, unlinked);
    }

    private static MemoryMapNode BuildNode(MemoryEntity entity, IReadOnlyDictionary<Guid, string[]> aliases,
        HashSet<Guid> factIds, Dictionary<Guid, List<MemoryRecord>> mentionsByEntity,
        Dictionary<Guid, MemoryRecord> memoryById, HashSet<Guid> shown)
    {
        var facts = factIds.OrderBy(id => memoryById[id].CreatedAt).ThenBy(id => id).Select(id => ToFact(memoryById[id])).ToArray();
        var mentions = (mentionsByEntity.GetValueOrDefault(entity.Id) ?? new List<MemoryRecord>())
            .Where(m => !factIds.Contains(m.Id)).Select(ToFact).ToArray();
        shown.UnionWith(factIds);
        shown.UnionWith(mentions.Select(m => m.Id));
        return new(entity.Id, entity.CanonicalName, aliases.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(), entity.EntityType,
            MemoryHybridRetriever.IsPersonalHub(entity.CanonicalName), entity.CreatedAt, facts, mentions);
    }

    private static MemoryMapFact ToFact(MemoryRecord memory) =>
        new(memory.Id, memory.Content, memory.CreatedAt, memory.ValidFrom, memory.ValidUntil, null, null);

    // Accent- and case-insensitive words: letters and digits only, so emoji and punctuation separate words.
    private static string[] Words(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        return WordPattern.Matches(plain.ToString().ToUpperInvariant()).Select(m => m.Value).ToArray();
    }
}
