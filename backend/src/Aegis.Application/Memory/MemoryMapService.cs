// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Read-only view of the memory graph for the map screen. Only Active content leaves the server.
public sealed class MemoryMapService(IMemoryStore store, TimeProvider clock, MemoryAutomaticOptions? options = null)
{
    public const int MaxLinks = 3000;
    public const int MaxFacts = 5000;

    private static readonly Regex WordPattern = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);

    public async Task<MemoryMapResponse> GetAsync(CancellationToken ct) =>
        Build(await store.LoadMapSourceAsync(ct), clock.GetUtcNow(), options?.OwnerName ?? "");

    public static MemoryMapResponse Build(MemoryMapSource source, DateTimeOffset now, string configuredOwner = "")
    {
        var truncated = false;
        // The store already filters; these checks keep forgotten or superseded content out even if it is passed in.
        // Groups and counts read every active memory; only the facts shown are cut at MaxFacts.
        var allMemories = source.Memories.Where(m => m.Status == MemoryStatus.Active)
            .OrderByDescending(Told).ThenBy(m => m.Id).ToArray();
        var memories = allMemories.Take(MaxFacts).ToArray();
        if (allMemories.Length > MaxFacts) truncated = true;
        var allById = allMemories.ToDictionary(m => m.Id);
        var memoryById = memories.ToDictionary(m => m.Id);
        var memoryIndex = allMemories.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var live = source.Entities.Where(e => e.RetiredAt is null).ToDictionary(e => e.Id);
        // A merged entity is shown as the end of its chain: its facts, links, names and aliases belong to that entity.
        // A missing or retired target keeps the entity itself; a cycle is won by its smallest id.
        Guid? Root(Guid id)
        {
            if (!live.ContainsKey(id)) return null;
            var path = new List<Guid>();
            var cur = id;
            while (live[cur].MergedIntoId is Guid next && live.ContainsKey(next))
            {
                if (path.Contains(cur)) return path.Skip(path.IndexOf(cur)).Min();
                if (path.Count == 100) break;
                path.Add(cur);
                cur = next;
            }
            return cur;
        }
        var entities = live.Keys.Where(id => Root(id) == id).ToDictionary(id => id, id => live[id]);
        var aliasLists = new Dictionary<Guid, List<string>>();
        void AddAlias(Guid root, string name)
        {
            if (!aliasLists.TryGetValue(root, out var list)) aliasLists[root] = list = [];
            list.Add(name);
        }
        foreach (var alias in source.Aliases)
            if (Root(alias.EntityId) is Guid root) AddAlias(root, alias.Alias);
        foreach (var entity in live.Values)
            if (Root(entity.Id) is Guid root && root != entity.Id) AddAlias(root, entity.CanonicalName);
        var aliases = aliasLists.ToDictionary(kv => kv.Key, kv => kv.Value.Distinct(StringComparer.Ordinal).ToArray());
        var evidence = source.Evidence.Where(v => allById.ContainsKey(v.MemoryId))
            .GroupBy(v => v.RelationId).ToDictionary(g => g.Key, g => g.Select(v => v.MemoryId).ToArray());
        // Only Resolved participants of active claims and non-retired entities take part in the map.
        var participantsByClaim = source.Participants
            .Where(p => p.Link == MemoryParticipantLink.Resolved && p.EntityId is Guid e && Root(e) is not null && allById.ContainsKey(p.ClaimId))
            .GroupBy(p => p.ClaimId).ToDictionary(g => g.Key, g => g.Select(p => (Entity: Root(p.EntityId!.Value)!.Value, p.Role)).DistinctBy(x => x.Entity).ToArray());
        // The owner is the entity marked IsOwner. Without one, the configured name counts only when exactly one entity has it.
        var ownerIds = live.Values.Where(e => e.IsOwner).Select(e => Root(e.Id)).OfType<Guid>().ToHashSet();
        if (ownerIds.Count == 0 && !string.IsNullOrWhiteSpace(configuredOwner))
        {
            var named = entities.Values.Where(e => string.Equals(e.CanonicalName.Trim(), configuredOwner.Trim(), StringComparison.OrdinalIgnoreCase)).Select(e => e.Id).ToArray();
            if (named.Length == 1) ownerIds.Add(named[0]);
        }
        var hasOwner = ownerIds.Count > 0;

        // Every entity with a valid link or a claim is a node (compact: facts only for the shown ones). Nodes are not capped.
        var nodeOrder = new List<Guid>();
        var nodeSet = new HashSet<Guid>();
        void Include(Guid id) { if (nodeSet.Add(id)) nodeOrder.Add(id); }
        // Links keep the store's most-recent-first order. All valid relations feed the groups; only MaxLinks are drawn.
        var validRelations = new List<(MemoryRelation Relation, Guid From, Guid To)>();
        foreach (var relation in source.Relations)
        {
            // A link without an active supporting memory would show content that was forgotten or superseded.
            if (relation.Status != MemoryStatus.Active || !evidence.ContainsKey(relation.Id) ||
                Root(relation.SubjectEntityId) is not Guid from || Root(relation.ObjectEntityId) is not Guid to || from == to) continue;
            validRelations.Add((relation, from, to));
            Include(from); Include(to);
        }
        var links = validRelations.Take(MaxLinks).ToList();
        if (validRelations.Count > MaxLinks) truncated = true;

        // Claims with Resolved participants: each is a fact of its participants' nodes, and two or more give one link per pair.
        var existingPairs = links.Select(r => PairKey(r.From, r.To)).ToHashSet();
        var claimPairs = new Dictionary<(Guid, Guid), (Guid From, Guid To, string Label, DateTimeOffset CreatedAt, List<Guid> Claims)>();
        var pairOrder = new List<(Guid, Guid)>();
        var claimNodes = new List<(MemoryRecord Memory, (Guid Entity, string Role)[] People)>();
        foreach (var memory in allMemories)
        {
            if (!participantsByClaim.TryGetValue(memory.Id, out var people)) continue;
            foreach (var p in people) Include(p.Entity);
            claimNodes.Add((memory, people));
            // Lines are drawn only for shown claims. Doubt, hearsay, impressions and plans stay as facts; only what is stated and real draws a line.
            if (!memoryById.ContainsKey(memory.Id) || people.Length < 2 || memory.Mode is not (null or MemoryMode.Actual) || memory.Certainty is not (null or MemoryCertainty.Firm) ||
                memory.Basis is not (null or MemoryBasis.Stated)) continue;
            // The owner anchors every pair when it takes part; otherwise the first participant does.
            var anchor = people.Select(p => p.Entity).FirstOrDefault(ownerIds.Contains);
            if (anchor == Guid.Empty) anchor = people[0].Entity;
            foreach (var other in people.Where(p => p.Entity != anchor))
            {
                var key = PairKey(anchor, other.Entity);
                if (existingPairs.Contains(key)) continue;
                if (!claimPairs.TryGetValue(key, out var pair))
                {
                    pair = (anchor, other.Entity, string.IsNullOrWhiteSpace(other.Role) ? "RELATED_TO" : other.Role, Told(memory), new List<Guid>());
                    claimPairs[key] = pair;
                    pairOrder.Add(key);
                }
                pair.Claims.Add(memory.Id);
            }
        }

        var factsByNode = nodeOrder.ToDictionary(id => id, _ => new HashSet<Guid>());
        foreach (var (memory, people) in claimNodes)
            if (memoryById.ContainsKey(memory.Id))
                foreach (var person in people) factsByNode[person.Entity].Add(memory.Id);
        var mapLinks = new List<MemoryMapLink>(links.Count);
        foreach (var (relation, from, to) in links)
        {
            var supporting = (evidence.GetValueOrDefault(relation.Id) ?? Array.Empty<Guid>()).Where(memoryById.ContainsKey).OrderBy(id => memoryIndex[id]).ToArray();
            factsByNode[from].UnionWith(supporting);
            factsByNode[to].UnionWith(supporting);
            var ended = relation.ValidUntil is { } until && until <= now;
            mapLinks.Add(new(relation.Id, from, to, relation.Predicate, ended,
                relation.ValidFrom, relation.ValidUntil, relation.CreatedAt, null, supporting));
        }

        foreach (var key in pairOrder)
        {
            if (mapLinks.Count == MaxLinks) { truncated = true; break; }
            var pair = claimPairs[key];
            var ended = pair.Claims.All(id => memoryById[id].ValidUntil <= now);
            mapLinks.Add(new(PairLinkId(key), pair.From, pair.To, pair.Label, ended, null,
                ended ? pair.Claims.Max(id => memoryById[id].ValidUntil) : null, pair.CreatedAt, null, pair.Claims));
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
            nodes.Add(BuildNode(entities[id], aliases, ownerIds, factsByNode[id], mentionsByEntity, memoryById, shown, now));
        var mentionOnly = mentionsByEntity.Keys.Where(id => !nodeSet.Contains(id))
            .OrderByDescending(id => entities[id].CreatedAt).ToArray();
        foreach (var id in mentionOnly)
        {
            nodes.Add(BuildNode(entities[id], aliases, ownerIds, new HashSet<Guid>(), mentionsByEntity, memoryById, shown, now));
        }

        // Groups read every valid claim and relation, before any cap; FirstTold is the first day the claim was told.
        var groupClaims = claimNodes.Select(c => new MemoryMapGroups.Claim(c.Memory.Id, c.Memory.ClaimIdentityHash ?? c.Memory.Id.ToString("N"),
            Told(c.Memory), IsCurrent(c.Memory.ValidFrom, c.Memory.ValidUntil, now), c.People, Weight(c.Memory), c.Memory.CreatedAt)).ToArray();
        var groupBonds = validRelations.Select(l => new MemoryMapGroups.Bond(l.From, l.To, l.Relation.Predicate, l.Relation.CreatedAt,
            IsCurrent(l.Relation.ValidFrom, l.Relation.ValidUntil, now),
            (evidence.GetValueOrDefault(l.Relation.Id) ?? []).Select(id => Weight(allById[id])).DefaultIfEmpty(1.0).Max())).ToArray();
        var groupEntities = nodes.Select(n => new MemoryMapGroups.Entity(n.Id, n.Name, n.Kind)).ToArray();
        // Without an owner there are no entity, theme or bond groups: only type groups remain, and the rest sits in the families.
        var groups = MemoryMapGroups.Build(hasOwner ? groupClaims : Array.Empty<MemoryMapGroups.Claim>(),
            hasOwner ? groupBonds : Array.Empty<MemoryMapGroups.Bond>(), groupEntities, ownerIds, now);
        for (var i = 0; i < nodes.Count; i++)
            if (groups.PrimaryKey.TryGetValue(nodes[i].Id, out var key)) nodes[i] = nodes[i] with { Group = key };

        var unlinked = memories.Where(m => !shown.Contains(m.Id)).Select(m => ToFact(m, now)).ToArray();
        return new(now, truncated, nodes, mapLinks, unlinked, groups.Groups, hasOwner);
    }

    // 1 for what is real, firm and stated; 0.5 for plans, doubts, impressions and hearsay (same test as the drawn lines).
    private static double Weight(MemoryRecord m) =>
        m.Mode is null or MemoryMode.Actual && m.Certainty is null or MemoryCertainty.Firm && m.Basis is null or MemoryBasis.Stated ? 1.0 : 0.5;

    private static DateTimeOffset Told(MemoryRecord memory) => memory.LastConfirmedAt ?? memory.CreatedAt;

    private static bool IsCurrent(DateTimeOffset? from, DateTimeOffset? until, DateTimeOffset now) =>
        (from is null || from <= now) && (until is null || until > now);

    private static (Guid, Guid) PairKey(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);

    // Same pair, same id on every request, so the client keeps its layout.
    private static Guid PairLinkId((Guid, Guid) key) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"{key.Item1:N}{key.Item2:N}")));

    private static MemoryMapNode BuildNode(MemoryEntity entity, IReadOnlyDictionary<Guid, string[]> aliases, HashSet<Guid> ownerIds,
        HashSet<Guid> factIds, Dictionary<Guid, List<MemoryRecord>> mentionsByEntity,
        Dictionary<Guid, MemoryRecord> memoryById, HashSet<Guid> shown, DateTimeOffset now)
    {
        var facts = factIds.OrderBy(id => Told(memoryById[id])).ThenBy(id => id).Select(id => ToFact(memoryById[id], now)).ToArray();
        var mentions = (mentionsByEntity.GetValueOrDefault(entity.Id) ?? new List<MemoryRecord>())
            .Where(m => !factIds.Contains(m.Id)).Select(m => ToFact(m, now)).ToArray();
        shown.UnionWith(factIds);
        shown.UnionWith(mentions.Select(m => m.Id));
        return new(entity.Id, entity.CanonicalName, aliases.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(), entity.EntityType,
            ownerIds.Contains(entity.Id), entity.CreatedAt, facts, mentions);
    }

    // CreatedAt of a fact is when it was last told (LastConfirmedAt, else creation); Ended marks what stopped being true.
    private static MemoryMapFact ToFact(MemoryRecord memory, DateTimeOffset now) =>
        new(memory.Id, memory.Content, Told(memory), memory.ValidFrom, memory.ValidUntil, null, null,
            memory.ValidUntil is { } until && until <= now, memory.TimeText, memory.TimePrecision.ToString());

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
