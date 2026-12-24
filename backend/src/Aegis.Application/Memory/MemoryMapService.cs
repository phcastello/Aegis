// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Read-only view of the memory graph for the map screen. Only Active content leaves the server.
public sealed class MemoryMapService(IMemoryStore store, TimeProvider clock, MemoryAutomaticOptions? options = null)
{
    public const int MaxLinks = 3000;
    public const int MaxFacts = 5000;
    // Facts or links of one entity, and results of a search: cut here, with the cut reported.
    public const int MaxDetail = 2000;
    public const int MaxSearch = 50;

    public async Task<MemoryMapResponse> GetAsync(CancellationToken ct) =>
        Build(await store.LoadFullMapSourceAsync(ct), clock.GetUtcNow(), options?.OwnerName ?? "");

    // Facts and links of one entity (a merged id answers for the entity it was merged into); null when no such entity exists.
    public async Task<MemoryMapEntityDetail?> GetEntityAsync(Guid id, CancellationToken ct) =>
        BuildDetail(await store.LoadFullMapSourceAsync(ct), clock.GetUtcNow(), id, options?.OwnerName ?? "");

    public async Task<MemoryMapSearchResult> SearchAsync(string query, CancellationToken ct)
    {
        var folded = string.Join(' ', Words(query ?? ""));
        if (folded.Length < 2) return new([], []);
        var found = await store.SearchMapAsync(query!.Trim()[..Math.Min(query.Trim().Length, 200)], MaxSearch, ct);
        var live = found.Entities.ToDictionary(e => e.Id);
        var roots = Roots(live);
        var entityIds = new List<Guid>();
        bool Matches(string name) => string.Join(' ', Words(name)).Contains(folded, StringComparison.Ordinal);
        foreach (var entity in found.Entities.OrderBy(e => e.CanonicalName, StringComparer.Ordinal).ThenBy(e => e.Id))
            if (Matches(entity.CanonicalName) && roots.TryGetValue(entity.Id, out var root) && !entityIds.Contains(root)) entityIds.Add(root);
        foreach (var alias in found.Aliases.OrderBy(a => a.Alias, StringComparer.Ordinal).ThenBy(a => a.Id))
            if (Matches(alias.Alias) && roots.TryGetValue(alias.EntityId, out var root) && !entityIds.Contains(root)) entityIds.Add(root);
        var now = clock.GetUtcNow();
        var facts = found.Memories.Where(m => m.Status == MemoryStatus.Active).Select(m => new MemoryMapSearchFact(ToFact(m, now, null, found.Outcomes),
            found.Participants.Where(p => p.ClaimId == m.Id && p.EntityId is Guid e && roots.ContainsKey(e)).Select(p => roots[p.EntityId!.Value]).Distinct().ToArray())).ToArray();
        return new(entityIds.Take(MaxSearch).ToArray(), facts);
    }

    public static MemoryMapResponse Build(MemoryMapSource source, DateTimeOffset now, string configuredOwner = "") =>
        Compose(source, now, configuredOwner, null);

    public static MemoryMapEntityDetail? BuildDetail(MemoryMapSource source, DateTimeOffset now, Guid id, string configuredOwner = "")
    {
        var root = Roots(source.Entities.Where(e => e.RetiredAt is null).ToDictionary(e => e.Id)).GetValueOrDefault(id);
        if (root == Guid.Empty) return null;
        var map = Compose(source, now, configuredOwner, root);
        var node = map.Nodes.FirstOrDefault(n => n.Id == root);
        if (node is null) return new(root, [], [], [], false);
        var links = map.Links.Where(l => l.From == root || l.To == root).ToArray();
        var truncated = node.Facts.Count > MaxDetail || node.Mentions.Count > MaxDetail || links.Length > MaxDetail;
        return new(root, node.Facts.Skip(Math.Max(0, node.Facts.Count - MaxDetail)).ToArray(), node.Mentions.Take(MaxDetail).ToArray(),
            links.Take(MaxDetail).ToArray(), truncated);
    }

    // Root of each live entity: a merged entity is shown as the end of its chain. A missing or retired target keeps the
    // entity itself; a cycle is won by its smallest id; a chain stops after 100 steps.
    private static Dictionary<Guid, Guid> Roots(IReadOnlyDictionary<Guid, MemoryEntity> live)
    {
        var roots = new Dictionary<Guid, Guid>(live.Count);
        foreach (var start in live.Keys)
        {
            var path = new List<Guid>();
            var seen = new HashSet<Guid>();
            var cur = start;
            Guid result;
            while (true)
            {
                if (!seen.Add(cur)) { result = path.Skip(path.IndexOf(cur)).Min(); break; }
                path.Add(cur);
                if (path.Count > 100 || live[cur].MergedIntoId is not Guid next || !live.ContainsKey(next)) { result = cur; break; }
                cur = next;
            }
            roots[start] = result;
        }
        return roots;
    }

    // focus: the entity whose facts and links are wanted in full; groups are then skipped and nothing is cut.
    private static MemoryMapResponse Compose(MemoryMapSource source, DateTimeOffset now, string configuredOwner, Guid? focus)
    {
        var truncated = false;
        var factLimit = focus is null ? MaxFacts : int.MaxValue;
        var linkLimit = focus is null ? MaxLinks : int.MaxValue;
        var firstTold = source.FirstTold ?? new Dictionary<Guid, DateTimeOffset>();
        var outcomes = source.Outcomes;
        // The store already filters; these checks keep forgotten or superseded content out even if it is passed in.
        // Groups and counts read every active memory; only the facts shown are cut at MaxFacts.
        var allMemories = source.Memories.Where(m => m.Status == MemoryStatus.Active)
            .OrderByDescending(Told).ThenBy(m => m.Id).ToArray();
        var memories = allMemories.Take(factLimit).ToArray();
        if (allMemories.Length > MaxFacts) truncated = true;
        var allById = allMemories.ToDictionary(m => m.Id);
        var memoryById = memories.ToDictionary(m => m.Id);
        var memoryIndex = allMemories.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var live = source.Entities.Where(e => e.RetiredAt is null).ToDictionary(e => e.Id);
        var roots = Roots(live);
        Guid? Root(Guid id) => roots.TryGetValue(id, out var root) ? root : null;
        var entities = live.Keys.Where(id => roots[id] == id).ToDictionary(id => id, id => live[id]);
        var aliasLists = new Dictionary<Guid, List<string>>();
        void AddAlias(Guid root, string name)
        {
            if (!aliasLists.TryGetValue(root, out var list)) aliasLists[root] = list = [];
            list.Add(name);
        }
        foreach (var alias in source.Aliases)
            if (Root(alias.EntityId) is Guid root) AddAlias(root, alias.Alias);
        foreach (var entity in live.Values)
            if (roots[entity.Id] is var root && root != entity.Id) AddAlias(root, entity.CanonicalName);
        var aliases = aliasLists.ToDictionary(kv => kv.Key, kv => kv.Value.Distinct(StringComparer.Ordinal).ToArray());
        var evidence = source.Evidence.Where(v => allById.ContainsKey(v.MemoryId))
            .GroupBy(v => v.RelationId).ToDictionary(g => g.Key, g => g.Select(v => v.MemoryId).ToArray());
        // Only Resolved participants of active claims and non-retired entities take part in the map.
        var participantsByClaim = source.Participants
            .Where(p => p.Link == MemoryParticipantLink.Resolved && p.EntityId is Guid e && roots.ContainsKey(e) && allById.ContainsKey(p.ClaimId))
            .GroupBy(p => p.ClaimId).ToDictionary(g => g.Key, g => g.Select(p => (Entity: roots[p.EntityId!.Value], p.Role)).DistinctBy(x => x.Entity).ToArray());
        // The owner is the entity marked IsOwner. Without one, the configured name counts only when exactly one entity has it.
        var ownerIds = live.Values.Where(e => e.IsOwner).Select(e => roots[e.Id]).ToHashSet();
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
        var links = validRelations.Take(linkLimit).ToList();

        // Claims with Resolved participants: each is a fact of its participants' nodes, and two or more give one link per pair.
        var existingPairs = validRelations.Select(r => PairKey(r.From, r.To)).ToHashSet();
        var claimPairs = new Dictionary<(Guid, Guid), (Guid From, Guid To, string Label, DateTimeOffset CreatedAt, List<Guid> Claims)>();
        var pairOrder = new List<(Guid, Guid)>();
        var claimNodes = new List<(MemoryRecord Memory, (Guid Entity, string Role)[] People)>();
        foreach (var memory in allMemories)
        {
            if (!participantsByClaim.TryGetValue(memory.Id, out var people)) continue;
            foreach (var p in people) Include(p.Entity);
            claimNodes.Add((memory, people));
            // Doubt, hearsay, impressions and plans stay as facts; only what is stated and real draws a line. A claim with more
            // than MaxPairParticipants people besides the owner draws none (3,000 people would be 3,000 lines or 4.5 million pairs).
            if (people.Length < 2 || memory.Mode is not (null or MemoryMode.Actual) || memory.Certainty is not (null or MemoryCertainty.Firm) ||
                memory.Basis is not (null or MemoryBasis.Stated) ||
                people.Count(p => !ownerIds.Contains(p.Entity)) > MemoryMapGroups.MaxPairParticipants) continue;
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
        var totalLinks = validRelations.Count + pairOrder.Count;
        if (totalLinks > MaxLinks) truncated = true;

        // Facts of a node: every active claim it takes part in (the real total); only the shown ones are sent.
        var factsByNode = nodeOrder.ToDictionary(id => id, _ => new HashSet<Guid>());
        var linkCount = nodeOrder.ToDictionary(id => id, _ => 0);
        foreach (var (memory, people) in claimNodes)
            foreach (var person in people) factsByNode[person.Entity].Add(memory.Id);
        var mapLinks = new List<MemoryMapLink>(Math.Min(totalLinks, linkLimit));
        foreach (var (relation, from, to) in validRelations)
        {
            var all = evidence.GetValueOrDefault(relation.Id) ?? Array.Empty<Guid>();
            factsByNode[from].UnionWith(all);
            factsByNode[to].UnionWith(all);
            linkCount[from]++; linkCount[to]++;
        }
        foreach (var (relation, from, to) in links)
        {
            var supporting = (evidence.GetValueOrDefault(relation.Id) ?? Array.Empty<Guid>()).Where(memoryById.ContainsKey).OrderBy(id => memoryIndex[id]).ToArray();
            var ended = relation.ValidUntil is { } until && until <= now;
            mapLinks.Add(new(relation.Id, from, to, relation.Predicate, ended,
                relation.ValidFrom, relation.ValidUntil, relation.CreatedAt, null, supporting));
        }
        foreach (var key in pairOrder)
        {
            var pair = claimPairs[key];
            linkCount[pair.From]++; linkCount[pair.To]++;
            if (mapLinks.Count >= linkLimit) continue;
            var ended = pair.Claims.All(id => allById[id].ValidUntil <= now);
            mapLinks.Add(new(PairLinkId(key), pair.From, pair.To, pair.Label, ended, null,
                ended ? pair.Claims.Max(id => allById[id].ValidUntil) : null, pair.CreatedAt, null, pair.Claims.Where(memoryById.ContainsKey).ToArray()));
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
        var firstWords = nameToEntity.Keys.Select(k => k.Split(' ')[0]).ToHashSet(StringComparer.Ordinal);
        var mentionsByEntity = new Dictionary<Guid, List<MemoryRecord>>();
        foreach (var memory in memories)
        {
            var words = Words(memory.Content);
            var found = new HashSet<Guid>();
            for (var start = 0; start < words.Length; start++)
                if (firstWords.Contains(words[start]))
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
        {
            if (focus is not null && id != focus) continue;
            nodes.Add(BuildNode(entities[id], aliases, ownerIds, factsByNode[id], mentionsByEntity, memoryById, shown, now, firstTold, outcomes, linkCount[id]));
        }
        var mentionOnly = mentionsByEntity.Keys.Where(id => !nodeSet.Contains(id) && (focus is null || id == focus))
            .OrderByDescending(id => entities[id].CreatedAt).ToArray();
        foreach (var id in mentionOnly)
            nodes.Add(BuildNode(entities[id], aliases, ownerIds, new HashSet<Guid>(), mentionsByEntity, memoryById, shown, now, firstTold, outcomes, 0));

        var groupList = new List<MemoryMapGroup>();
        if (focus is null)
        {
            // Groups read every valid claim and relation, before any cap; First is the first day the claim was told.
            var groupClaims = claimNodes.Select(c => new MemoryMapGroups.Claim(c.Memory.Id, c.Memory.ClaimIdentityHash ?? c.Memory.Id.ToString("N"),
                Told(c.Memory), IsCurrent(c.Memory.ValidFrom, c.Memory.ValidUntil, now), c.People, Weight(c.Memory),
                firstTold.TryGetValue(c.Memory.Id, out var first) ? first : null, c.Memory.CreatedAt)).ToArray();
            var groupBonds = validRelations.Select(l => new MemoryMapGroups.Bond(l.From, l.To, l.Relation.Predicate, l.Relation.CreatedAt,
                IsCurrent(l.Relation.ValidFrom, l.Relation.ValidUntil, now),
                (evidence.GetValueOrDefault(l.Relation.Id) ?? []).Select(id => Weight(allById[id])).DefaultIfEmpty(1.0).Max())).ToArray();
            var groupEntities = nodes.Select(n => new MemoryMapGroups.Entity(n.Id, n.Name, n.Kind)).ToArray();
            // Without an owner there are no entity, theme or bond groups: only type groups remain, and the rest sits in the families.
            var groups = MemoryMapGroups.Build(hasOwner ? groupClaims : Array.Empty<MemoryMapGroups.Claim>(),
                hasOwner ? groupBonds : Array.Empty<MemoryMapGroups.Bond>(), groupEntities, ownerIds, now);
            for (var i = 0; i < nodes.Count; i++)
                if (groups.PrimaryKey.TryGetValue(nodes[i].Id, out var key)) nodes[i] = nodes[i] with { Group = key };
            groupList.AddRange(groups.Groups);
        }

        var unlinked = focus is not null ? Array.Empty<MemoryMapFact>() : memories.Where(m => !shown.Contains(m.Id)).Select(m => ToFact(m, now, firstTold, outcomes)).ToArray();
        return new(now, truncated, nodes, mapLinks, unlinked, groupList, hasOwner, allMemories.Length, totalLinks);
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
        HashSet<Guid> allFactIds, Dictionary<Guid, List<MemoryRecord>> mentionsByEntity,
        Dictionary<Guid, MemoryRecord> memoryById, HashSet<Guid> shown, DateTimeOffset now,
        IReadOnlyDictionary<Guid, DateTimeOffset>? firstTold, IReadOnlyDictionary<Guid, MemoryClaimEffect>? outcomes, int linkCount)
    {
        var factIds = allFactIds.Where(memoryById.ContainsKey).ToArray();
        var facts = factIds.OrderBy(id => Told(memoryById[id])).ThenBy(id => id).Select(id => ToFact(memoryById[id], now, firstTold, outcomes)).ToArray();
        var mentions = (mentionsByEntity.GetValueOrDefault(entity.Id) ?? new List<MemoryRecord>())
            .Where(m => !allFactIds.Contains(m.Id)).Select(m => ToFact(m, now, firstTold, outcomes)).ToArray();
        shown.UnionWith(factIds);
        shown.UnionWith(mentions.Select(m => m.Id));
        return new(entity.Id, entity.CanonicalName, aliases.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(), entity.EntityType,
            ownerIds.Contains(entity.Id), entity.CreatedAt, facts, mentions, null, allFactIds.Count, linkCount);
    }

    // CreatedAt of a fact is when it was last told (LastConfirmedAt, else creation); FirstToldAt is its earliest evidence;
    // Ended marks what stopped being true. A plan is never read as having happened: its planned period is left out of the legacy fields.
    private static MemoryMapFact ToFact(MemoryRecord memory, DateTimeOffset now, IReadOnlyDictionary<Guid, DateTimeOffset>? firstTold,
        IReadOnlyDictionary<Guid, MemoryClaimEffect>? outcomes)
    {
        var outcome = outcomes is not null && outcomes.TryGetValue(memory.Id, out var effect) ? effect : (MemoryClaimEffect?)null;
        var planned = memory.Mode == MemoryMode.Intended;
        return new(memory.Id, memory.Content, Told(memory), planned ? null : memory.ValidFrom, planned ? null : memory.ValidUntil, null, null,
            MemoryTimePhrase.Ended(memory, now, outcome), planned ? null : memory.TimeText, memory.TimePrecision.ToString(),
            firstTold is not null && firstTold.TryGetValue(memory.Id, out var first) ? first : null,
            memory.Mode is null ? null : planned ? "intended" : "actual", MemoryTimePhrase.ForMap(memory, now, outcome));
    }

    // Accent- and case-insensitive words: letters and digits only, so emoji and punctuation separate words.
    private static string[] Words(string text)
    {
        var plain = Ascii.IsValid(text) ? text : text.Normalize(NormalizationForm.FormD);
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in plain)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c) || category is UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber) word.Append(char.ToUpperInvariant(c));
            else if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); }
        }
        if (word.Length > 0) words.Add(word.ToString());
        return words.ToArray();
    }
}
