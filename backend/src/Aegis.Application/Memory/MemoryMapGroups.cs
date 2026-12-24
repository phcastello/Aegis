// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aegis.Application.Memory;

// Groups of the memory map, derived on every request from claims and links. Nothing is stored, so the same data
// gives the same groups whatever the input order. Rules and sources: docs/v0.10.0/mapa-da-memoria.md.
public static class MemoryMapGroups
{
    public const int MinClaimsForEntityGroups = 30;
    public const int MaxGroupsPerEntity = 3;
    public const int MinOwn = 5;
    public const int MinDays = 3;
    public const int MinRelationMembers = 4;
    public const int MinTypeMembers = 6;
    // A claim with more participants than this makes no pairs (3 000 people would be 4.5 million); it still counts as a fact of each.
    public const int MaxPairParticipants = 12;
    public const int MinThemeMembers = 5;
    // An entity linked to fewer people than this is never a hub, whatever the median: removing a far-away entity must not change it.
    public const int MinHubDegree = 12;
    // Share of a community's weight that must stay inside it; a theme that already existed at the checkpoint keeps a lower bar.
    public const double ThemeInside = 0.6;
    public const double ThemeInsideLow = 0.5;
    public const double ThemeLargestEntityShare = 0.7;
    // Louvain resolution: the null model of modularity. Chosen with the synthetic sets (see the comparison in the docs).
    public const double DefaultResolution = 1.0;
    // Featured groups get a caption at once; the last place is held by the checkpoint holder unless a challenger wins by the margin.
    public const int MaxFeatured = 12;
    public const int FeaturedEntities = 5;
    public const int FeaturedBonds = 2;
    public const int FeaturedThemes = 2;
    public const double FeaturedMargin = 0.2;
    // Score thresholds: tuned with the synthetic sets only (tests), never with one real memory.
    public const double High = 4.0;
    public const double Low = 0.7 * High;

    // How communities are found. None leaves only entity, bond and type groups (the baseline of the comparison).
    public enum ThemeMethod { Louvain, LabelPropagation, None }

    // Told = LastConfirmedAt ?? CreatedAt. Key = claim identity, so repeated evidence of one claim counts once.
    // Weight: 1 for Actual, Firm or Stated (or legacy), 0.5 for Intended, Tentative, Impression or Reported.
    // FirstTold is the earliest evidence (when the claim was first told, whatever day it was imported); days read it, Told is the
    // last time. Created is when this memory recorded the claim: only the monthly checkpoint reads it.
    public sealed record Claim(Guid Id, string Key, DateTimeOffset Told, bool Current, IReadOnlyList<(Guid Entity, string Role)> Participants,
        double Weight = 1.0, DateTimeOffset? FirstTold = null, DateTimeOffset? Created = null)
    {
        public DateTimeOffset First => FirstTold ?? Told;
        public DateTimeOffset Recorded => Created ?? First;
    }
    public sealed record Bond(Guid Subject, Guid Object, string Predicate, DateTimeOffset CreatedAt, bool Current, double Weight = 1.0);
    // Kind is the type's group key (filled by Build, one lookup per distinct type).
    public sealed record Entity(Guid Id, string Name, string? Type, string? Kind = null);
    public sealed record Result(IReadOnlyList<MemoryMapGroup> Groups, IReadOnlyDictionary<Guid, string> PrimaryKey);

    private sealed record Theme(string Key, string Label, List<Guid> Members);

    private static readonly Regex LetterRun = new(@"\p{L}+", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> FamilyWords = new(StringComparer.Ordinal)
    {
        "PAI", "PAIS", "MAE", "MAES", "FILHO", "FILHA", "FILHOS", "FILHAS", "IRMAO", "IRMA", "IRMAOS", "IRMAS",
        "AVO", "AVOS", "AVOZINHO", "AVOZINHA", "TIO", "TIA", "TIOS", "TIAS", "PRIMO", "PRIMA", "PRIMOS", "PRIMAS",
        "SOBRINHO", "SOBRINHA", "NETO", "NETA", "MARIDO", "ESPOSA", "ESPOSO", "COMPANHEIRO", "COMPANHEIRA", "CONJUGE",
        "SOGRO", "SOGRA", "GENRO", "NORA", "CUNHADO", "CUNHADA", "PADRASTO", "MADRASTA", "ENTEADO", "ENTEADA",
        "FAMILIA", "FAMILIAR", "PARENTE", "MARRIED", "PARENT", "FATHER", "MOTHER", "SON", "DAUGHTER", "BROTHER", "SISTER",
        "SPOUSE", "HUSBAND", "WIFE", "FAMILY", "GRANDFATHER", "GRANDMOTHER", "UNCLE", "AUNT", "COUSIN", "NEPHEW", "NIECE",
        "CHILD", "SIBLING",
    };
    private static readonly HashSet<string> FriendWords = new HashSet<string>(StringComparer.Ordinal) { "AMIGO", "AMIGA", "AMIGOS", "AMIGAS", "FRIEND", "FRIENDS" };
    // Captions only for the known kinds; other types get their own name in title case.
    private static readonly Dictionary<string, string> TypeLabels = new(StringComparer.Ordinal)
    {
        ["PERSON"] = "Pessoas", ["PLACE"] = "Lugares", ["THING"] = "Coisas", ["PROJECT"] = "Projetos",
        ["EVENT"] = "Eventos", ["PET"] = "Animais", ["ORGANIZATION"] = "Organizações", ["GAME"] = "Jogos",
    };

    public static Result Build(IReadOnlyList<Claim> claimInput, IReadOnlyList<Bond> bondInput, IReadOnlyList<Entity> entityInput,
        IReadOnlySet<Guid> owners, DateTimeOffset now, ThemeMethod themeMethod = ThemeMethod.Louvain, double resolution = DefaultResolution)
    {
        // Sorting first makes every sum and tie independent of the order the caller used.
        var claims = claimInput.GroupBy(c => c.Key, StringComparer.Ordinal)
            .Select(g => g.OrderBy(c => c.First).ThenBy(c => c.Id).First())
            .OrderBy(c => c.Id).ToArray();
        var bonds = bondInput.OrderBy(b => b.Subject).ThenBy(b => b.Object).ThenBy(b => b.Predicate, StringComparer.Ordinal).ToArray();
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        var entities = entityInput.Where(e => !owners.Contains(e.Id)).OrderBy(e => e.Id)
            .Select(e => e.Type is null ? e : e with { Kind = kinds.TryGetValue(e.Type, out var k) ? k : kinds[e.Type] = TypeKey(e.Type) }).ToArray();
        var byId = entities.ToDictionary(e => e.Id);

        // What the map knew at the checkpoint (first day of the month): the same rules on the claims recorded before it.
        // So a history imported today does not rewrite the checkpoint, however old its evidence.
        var checkpoint = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var known = Analyse(claims.Where(c => c.Recorded < checkpoint).ToArray(), bonds.Where(b => b.CreatedAt < checkpoint).ToArray(),
            entities, byId, owners, themeMethod, resolution, null);
        return Analyse(claims, bonds, entities, byId, owners, themeMethod, resolution, known).Result;
    }

    // Anchors, themes and featured keys are kept so that the next analysis can hold them (stability, no stored state).
    private sealed record State(Result Result, List<Guid> Anchors, List<Theme> Themes, List<string> Featured);

    private static State Analyse(Claim[] claims, Bond[] bonds, Entity[] entities, IReadOnlyDictionary<Guid, Entity> byId, IReadOnlySet<Guid> owners,
        ThemeMethod themeMethod, double resolution, State? known)
    {
        var current = new Graph(claims, bonds, owners);

        // An anchor promoted at the checkpoint stays while its score is at least Low; a new one needs High.
        var previous = known?.Anchors ?? new List<Guid>();
        var anchors = new List<Guid>();
        if (current.ClaimCount >= MinClaimsForEntityGroups)
        {
            var rank = previous.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            anchors = current.Measures()
                .Where(kv => byId.ContainsKey(kv.Key) && ((kv.Value.Eligible && kv.Value.Score >= High) || (rank.ContainsKey(kv.Key) && kv.Value.Score >= Low)))
                .OrderBy(kv => rank.TryGetValue(kv.Key, out var r) ? r : int.MaxValue)
                .ThenByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Key)
                .Select(kv => kv.Key).ToList();
        }

        var members = GroupMembers(current, anchors);
        // An entity sits in at most MaxGroupsPerEntity entity groups: those where most of its weight goes.
        var placements = new Dictionary<Guid, List<(int Group, double Share)>>();
        for (var g = 0; g < anchors.Count; g++)
            foreach (var id in members[g])
            {
                var share = id == anchors[g] ? 2.0 : current.Share(id, members[g]);
                if (!placements.TryGetValue(id, out var list)) placements[id] = list = [];
                list.Add((g, share));
            }
        foreach (var (id, list) in placements)
            foreach (var (g, _) in list.OrderByDescending(p => p.Share).ThenBy(p => p.Group).Skip(MaxGroupsPerEntity))
                if (anchors[g] != id) members[g].Remove(id);

        var themes = DetectThemes(current, byId, owners, claims, members, themeMethod, resolution, known?.Themes ?? new List<Theme>());
        var themeSets = themes.Select(t => t.Members.ToHashSet()).ToList();

        // Bond groups: people with the same kind of current bond with the owner.
        var kindOf = new Dictionary<Guid, string>();
        var kindWords = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? KindCached(string text) => kindWords.TryGetValue(text, out var k) ? k : kindWords[text] = KindOf(text);
        void Record(Guid person, string? kind)
        {
            // Words like "sister" or "friend" are a bond whoever they name ("my sisters" may be recorded as a group). Any other word is
            // one only for someone: a thing the owner used, played or bought is grouped by its own kind.
            if (kind is null || !byId.TryGetValue(person, out var who) ||
                who.Kind is not ("PERSON" or "PET") && BondVocabulary.All(v => v.Kind != kind)) return;
            if (!kindOf.TryGetValue(person, out var prior) || PreferKind(kind, prior)) kindOf[person] = kind;
        }
        foreach (var bond in bonds)
        {
            if (!bond.Current || bond.Weight < 1 || owners.Contains(bond.Subject) == owners.Contains(bond.Object)) continue;
            Record(owners.Contains(bond.Subject) ? bond.Object : bond.Subject, KindCached(bond.Predicate));
        }
        // A bond from a claim counts only when the claim has exactly two people: the owner and that person.
        foreach (var claim in claims.Where(c => c.Current && c.Weight >= 1 && c.Participants.Select(p => p.Entity).Distinct().Count() == 2))
            if (claim.Participants.Any(p => owners.Contains(p.Entity)))
                foreach (var (entity, role) in claim.Participants)
                    if (!owners.Contains(entity)) Record(entity, KindCached(role));
        var relationGroups = kindOf.Values.Distinct().ToList()
            .Select(kind => (Kind: kind, Members: entities.Where(e => kindOf.TryGetValue(e.Id, out var k) && k == kind).Select(e => e.Id).ToList()))
            .Where(r => r.Members.Count >= MinRelationMembers)
            .OrderBy(r => KindRank(r.Kind)).ThenBy(r => r.Kind, StringComparer.Ordinal).ToList();

        // Type groups: the same kind, counted among the entities that are not anchors (anchors keep their own group).
        var anchorSet = anchors.ToHashSet();
        var typeGroups = entities.Where(e => e.Type is not null && !anchorSet.Contains(e.Id))
            .GroupBy(e => e.Kind!, StringComparer.Ordinal)
            .Where(g => g.Count() >= MinTypeMembers)
            .Select(g => (Type: g.Key, Members: g.Select(e => e.Id).ToList()))
            .OrderByDescending(g => g.Members.Count).ThenBy(g => g.Type, StringComparer.Ordinal).ToList();

        var groups = new List<MemoryMapGroup>();
        var primary = new Dictionary<Guid, string>();
        for (var g = 0; g < anchors.Count; g++)
        {
            var key = $"e:{anchors[g]:D}";
            groups.Add(new(key, "entity", anchors[g], byId[anchors[g]].Name, members[g].OrderBy(id => id).ToArray()));
            primary[anchors[g]] = key;
        }
        foreach (var theme in themes)
            groups.Add(new(theme.Key, "theme", null, theme.Label, theme.Members));
        foreach (var (kind, people) in relationGroups)
            groups.Add(new($"b:{kind}", "bond", null, BondCaption(kind), people));
        foreach (var t in typeGroups)
            groups.Add(new($"t:{t.Type}", "type", null, TypeLabel(t.Type), t.Members));

        // Each other entity sits where most of its weight goes among the entity groups and themes it belongs to, else bond, else type.
        // Candidates are listed once per entity (entity groups first, then themes), so no entity is compared with every group.
        var candidates = new Dictionary<Guid, List<(string Key, ISet<Guid> Set)>>();
        void Candidate(Guid id, string key, ISet<Guid> set)
        {
            if (!candidates.TryGetValue(id, out var list)) candidates[id] = list = [];
            list.Add((key, set));
        }
        for (var g = 0; g < anchors.Count; g++)
            foreach (var id in members[g]) Candidate(id, $"e:{anchors[g]:D}", members[g]);
        for (var t = 0; t < themes.Count; t++)
            foreach (var id in themeSets[t]) Candidate(id, themes[t].Key, themeSets[t]);
        var bondKinds = relationGroups.Select(r => r.Kind).ToHashSet();
        var typeKeys = typeGroups.Select(t => t.Type).ToHashSet();
        foreach (var entity in entities)
        {
            if (primary.ContainsKey(entity.Id)) continue;
            var best = (Key: (string?)null, Share: -1.0);
            if (candidates.TryGetValue(entity.Id, out var list))
                foreach (var (key, set) in list)
                {
                    var share = current.Share(entity.Id, set);
                    if (share > best.Share) best = (key, share);
                }
            if (best.Key is not null) { primary[entity.Id] = best.Key; continue; }
            if (kindOf.TryGetValue(entity.Id, out var kind) && bondKinds.Contains(kind)) { primary[entity.Id] = $"b:{kind}"; continue; }
            if (entity.Kind is { } type && typeKeys.Contains(type)) primary[entity.Id] = $"t:{type}";
        }

        var featured = FeaturedKeys(groups, claims, owners, known?.Featured ?? new List<string>());
        for (var i = 0; i < groups.Count; i++)
            if (featured.Contains(groups[i].Key)) groups[i] = groups[i] with { Featured = true };
        return new(new Result(groups, primary), anchors, themes, featured.ToList());
    }

    // Featured: the groups that get a caption at once. The broad kinds touch the most facts of any memory, so by facts alone they
    // would hide what is particular to this one: entities, bonds and themes have places of their own, and the rest go by facts.
    // An entity counts the facts it takes part in, the others the facts that touch a member. The last place of each share is kept
    // by the checkpoint holder unless a challenger wins by FeaturedMargin.
    private static HashSet<string> FeaturedKeys(List<MemoryMapGroup> groups, Claim[] claims, IReadOnlySet<Guid> owners, IReadOnlyList<string> previousFeatured)
    {
        // One pass over the claims: each current claim counts once for every group that holds one of its non-owner participants.
        var groupsOf = new Dictionary<Guid, List<string>>();
        foreach (var g in groups)
            foreach (var id in g.Members)
            {
                if (!groupsOf.TryGetValue(id, out var list)) groupsOf[id] = list = [];
                list.Add(g.Key);
            }
        var facts = groups.ToDictionary(g => g.Key, _ => 0);
        var touched = new HashSet<string>();
        foreach (var claim in claims)
        {
            if (!claim.Current) continue;
            touched.Clear();
            foreach (var (entity, _) in claim.Participants)
                if (!owners.Contains(entity) && groupsOf.TryGetValue(entity, out var keys)) touched.UnionWith(keys);
            foreach (var key in touched) facts[key]++;
        }
        var own = claims.Where(c => c.Current).SelectMany(c => c.Participants.Select(p => p.Entity).Distinct())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        foreach (var g in groups)
            if (g.EntityId is { } id) facts[g.Key] = own.GetValueOrDefault(id);
        var top = new HashSet<string>(StringComparer.Ordinal);
        void Take(IEnumerable<MemoryMapGroup> from, int places)
        {
            var ranked = from.Select(g => g.Key).Where(k => !top.Contains(k)).OrderByDescending(k => facts[k]).ThenBy(k => k, StringComparer.Ordinal).ToList();
            if (places <= 0 || ranked.Count == 0) return;
            top.UnionWith(ranked.Take(places - 1));
            var challenger = ranked.Skip(places - 1).FirstOrDefault();
            var holder = ranked.Skip(places - 1).FirstOrDefault(previousFeatured.Contains);
            if ((holder is not null && facts[challenger!] < (1 + FeaturedMargin) * facts[holder] ? holder : challenger) is { } last) top.Add(last);
        }
        Take(groups.Where(g => g.Kind == "entity"), FeaturedEntities);
        Take(groups.Where(g => g.Kind == "bond"), FeaturedBonds);
        // A theme that holds an entity already shown would name the same thing twice.
        var shown = groups.Where(g => top.Contains(g.Key) && g.EntityId is not null).Select(g => g.EntityId!.Value).ToHashSet();
        var themes = groups.Where(g => g.Kind == "theme" && !g.Members.Any(shown.Contains)).ToList();
        Take(themes, FeaturedThemes);
        Take(groups.Where(g => g.Kind != "theme" || themes.Contains(g)), MaxFeatured - top.Count);
        return top;
    }

    // Members: the anchor, its satellites, and neighbours with a quarter of their weight on it.
    private static List<HashSet<Guid>> GroupMembers(Graph graph, IReadOnlyList<Guid> anchors)
    {
        var members = new List<HashSet<Guid>>();
        foreach (var anchor in anchors)
        {
            var set = graph.Satellites(anchor);
            set.Add(anchor);
            foreach (var (neighbour, weight) in graph.Neighbours(anchor))
                if (weight >= 0.25 * graph.Total(neighbour)) set.Add(neighbour);
            members.Add(set);
        }
        return members;
    }

    // A community is a theme only when it has enough members, two or more kinds, facts from enough days, weight that
    // stays inside, no single entity group holding most of it, and a name that is reliable. An existing theme keeps its key.
    private static List<Theme> DetectThemes(Graph graph, IReadOnlyDictionary<Guid, Entity> byId, IReadOnlySet<Guid> owners,
        IReadOnlyList<Claim> claims, IReadOnlyList<HashSet<Guid>> entityGroups, ThemeMethod method, double resolution, IReadOnlyList<Theme> previous)
    {
        var nodes = graph.Nodes.Where(byId.ContainsKey).OrderBy(id => id).ToArray();
        if (method == ThemeMethod.None || nodes.Length < MinThemeMembers) return [];
        var index = new Dictionary<Guid, int>();
        for (var i = 0; i < nodes.Length; i++) index[nodes[i]] = i;
        var edges = graph.Edges().Where(e => index.ContainsKey(e.A) && index.ContainsKey(e.B))
            .Select(e => (index[e.A], index[e.B], e.W)).ToList();
        // Damping by degree: a transversal entity (a language, a city, a tool) links to many people, so it stays out of the
        // partition and joins afterwards the community where most of its weight goes. Its overlap then lists it where it reaches.
        var neighbours = new int[nodes.Length];
        foreach (var (a, b, _) in edges) { neighbours[a]++; neighbours[b]++; }
        // The median reads only entities with two or more links: leaves (the students of a class) must not make everyone a hub.
        var linked = neighbours.Where(x => x >= 2).OrderBy(x => x).ToArray();
        var median = linked.Length == 0 ? 1 : linked[linked.Length / 2];
        var hub = neighbours.Select(count => count >= Math.Max(MinHubDegree, 2 * median)).ToArray();
        var core = edges.Where(e => !hub[e.Item1] && !hub[e.Item2]).ToList();
        var found = method == ThemeMethod.Louvain
            ? Communities.Louvain(nodes.Length, core, resolution)
            : Communities.LabelPropagation(nodes.Length, core);
        var label = Communities.AttachHubs(found, edges, hub);
        var communities = Enumerable.Range(0, nodes.Length).GroupBy(i => label[i])
            .Select(g => g.Select(i => nodes[i]).OrderBy(id => id).ToList()).OrderBy(c => c[0]).ToList();
        var previousSets = previous.Select(p => (p.Key, Set: p.Members.ToHashSet())).ToList();
        // Hubs are not evidence for or against a community, so their weight is left out of the inside ratio.
        var hubIds = nodes.Where((_, i) => hub[i]).ToHashSet();
        // Claims of two or more people (without owner and hubs), indexed by person, so each community reads only its own claims.
        var claimPeople = claims.Where(c => c.Current).Select(c => (Day: DateOnly.FromDateTime(c.First.UtcDateTime),
            People: c.Participants.Select(p => p.Entity).Where(e => !owners.Contains(e) && !hubIds.Contains(e)).Distinct().ToArray()))
            .Where(c => c.People.Length >= 2).ToArray();
        var claimsOfPerson = new Dictionary<Guid, List<int>>();
        for (var i = 0; i < claimPeople.Length; i++)
            foreach (var person in claimPeople[i].People)
            {
                if (!claimsOfPerson.TryGetValue(person, out var list)) claimsOfPerson[person] = list = [];
                list.Add(i);
            }

        var entityGroupsOf = new Dictionary<Guid, List<int>>();
        for (var g = 0; g < entityGroups.Count; g++)
            foreach (var id in entityGroups[g])
            {
                if (!entityGroupsOf.TryGetValue(id, out var list)) entityGroupsOf[id] = list = [];
                list.Add(g);
            }
        var themes = new List<Theme>();
        var candidates = new List<(List<Guid> Members, string Name, double Ratio, List<Guid> Strongest)>();
        foreach (var members in communities)
        {
            if (members.Count < MinThemeMembers) continue;
            var set = members.ToHashSet();
            var kinds = members.Select(id => byId[id].Kind).Where(t => t is not null).Distinct().Count();
            if (kinds < 2) continue;
            var inner = members.ToDictionary(id => id, id => graph.Neighbours(id).Where(n => set.Contains(n.Neighbour) && !hubIds.Contains(n.Neighbour)).Sum(n => n.Weight));
            var total = members.Sum(id => graph.Neighbours(id).Where(n => !hubIds.Contains(n.Neighbour)).Sum(n => n.Weight));
            var ratio = total == 0 ? 0 : inner.Values.Sum() / total;
            var perGroup = new Dictionary<int, int>();
            foreach (var id in members)
                if (entityGroupsOf.TryGetValue(id, out var inGroups))
                    foreach (var g in inGroups) perGroup[g] = perGroup.GetValueOrDefault(g) + 1;
            var largestGroup = perGroup.Count == 0 ? 0 : perGroup.Values.Max();
            if (largestGroup >= ThemeLargestEntityShare * members.Count) continue;
            var days = members.SelectMany(id => claimsOfPerson.TryGetValue(id, out var list) ? list : [])
                .Distinct().Where(i => claimPeople[i].People.All(set.Contains)).Select(i => claimPeople[i].Day).Distinct().Count();
            if (days < MinDays) continue;
            if (ratio < ThemeInsideLow || ThemeName(members, set, inner, graph, byId) is not { } name) continue;
            candidates.Add((members, name, ratio, members.OrderByDescending(id => inner[id]).ThenBy(id => id).ToList()));
        }

        // A community continues at most one previous theme and a previous theme continues in at most one community (largest overlap
        // first): when a theme splits, two groups never share a key.
        var keys = new string?[candidates.Count];
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in candidates.SelectMany((c, i) => previousSets.Select(p => (Index: i, p.Key, Overlap: c.Members.Count(p.Set.Contains))))
            .Where(x => x.Overlap * 2 >= candidates[x.Index].Members.Count)
            .OrderByDescending(x => x.Overlap).ThenBy(x => x.Key, StringComparer.Ordinal).ThenBy(x => x.Index))
            if (keys[match.Index] is null && usedKeys.Add(match.Key)) keys[match.Index] = match.Key;
        for (var i = 0; i < candidates.Count; i++)
        {
            var (members, name, ratio, strongest) = candidates[i];
            if (keys[i] is null)
            {
                if (ratio < ThemeInside) continue;
                keys[i] = strongest.Select(id => $"c:{id:D}").First(usedKeys.Add);
            }
            themes.Add(new(keys[i]!, name, members));
        }

        // Overlap: an entity with a quarter of its weight inside another theme is listed there too.
        // Hubs do not carry overlap: otherwise a language would pull into one theme every member linked to it.
        var sets = themes.Select(t => t.Members.ToHashSet()).ToList();
        var themesOf = new Dictionary<Guid, List<int>>();
        for (var t = 0; t < sets.Count; t++)
            foreach (var id in sets[t])
            {
                if (!themesOf.TryGetValue(id, out var list)) themesOf[id] = list = [];
                list.Add(t);
            }
        if (themes.Count > 0)
            foreach (var node in nodes)
            {
                var total = 0.0;
                var inside = new double[themes.Count];
                foreach (var (neighbour, weight) in graph.Neighbours(node))
                {
                    if (hubIds.Contains(neighbour)) continue;
                    total += weight;
                    if (themesOf.TryGetValue(neighbour, out var inThemes))
                        foreach (var t in inThemes) inside[t] += weight;
                }
                if (total == 0) continue;
                for (var t = 0; t < themes.Count; t++)
                    if (!sets[t].Contains(node) && inside[t] / total >= 0.25) themes[t].Members.Add(node);
            }
        foreach (var theme in themes) theme.Members.Sort();
        return themes;
    }

    // The entity with the most weight inside when it touches at least half of the members; else the two strongest, "A e B"
    // when they cover at least 40 %; else no reliable name, and the community is not a theme.
    private static string? ThemeName(List<Guid> members, HashSet<Guid> set, Dictionary<Guid, double> inner, Graph graph, IReadOnlyDictionary<Guid, Entity> byId)
    {
        var top = members.OrderByDescending(id => inner[id]).ThenBy(id => id).First();
        var topNeighbours = graph.Neighbours(top).Where(n => set.Contains(n.Neighbour) && n.Weight > 0).Select(n => n.Neighbour).ToHashSet();
        if ((topNeighbours.Count + 1) * 2 >= members.Count) return Clip(byId[top].Name);
        var second = members.Where(id => id != top).OrderByDescending(id => inner[id]).ThenBy(id => id).First();
        var secondNeighbours = graph.Neighbours(second).Where(n => set.Contains(n.Neighbour) && n.Weight > 0).Select(n => n.Neighbour).ToHashSet();
        var cover = members.Count(m => m == top || m == second || topNeighbours.Contains(m) || secondNeighbours.Contains(m));
        return cover * 10 < members.Count * 4 ? null : Clip($"{byId[top].Name} e {byId[second].Name}");
    }

    private static string Clip(string name) => name.Length <= 40 ? name : name[..39] + "…";

    private static int KindRank(string kind)
    {
        var rank = Array.FindIndex(BondVocabulary, v => v.Kind == kind);
        return rank < 0 ? BondVocabulary.Length : rank;
    }

    private static bool PreferKind(string kind, string known) =>
        KindRank(kind) < KindRank(known) || KindRank(kind) == KindRank(known) && string.CompareOrdinal(kind, known) < 0;

    // Bond kinds from the small vocabulary come first; any other predicate forms its own kind.
    private static readonly (string Kind, string Caption, HashSet<string> Words)[] BondVocabulary =
    [
        ("family", "Família", FamilyWords),
        ("friends", "Amigos", FriendWords),
        ("partner", "Parceiros", new HashSet<string>(StringComparer.Ordinal) { "PARCEIRO", "PARCEIRA", "NAMORADO", "NAMORADA", "PARTNER", "LOVER", "BOYFRIEND", "GIRLFRIEND" }),
        ("work", "Trabalho", new HashSet<string>(StringComparer.Ordinal) { "TRABALHO", "COLEGA", "CHEFE", "EMPREGADOR", "EMPREGADA", "EMPREGADO", "CLIENTE", "SOCIO", "SOCIA", "WORK", "COLLEAGUE", "BOSS", "EMPLOYER", "CLIENT" }),
        ("study", "Estudo", new HashSet<string>(StringComparer.Ordinal) { "ESTUDA", "ESTUDANTE", "ALUNO", "ALUNA", "PROFESSOR", "PROFESSORA", "TURMA", "STUDY", "STUDENT", "TEACHER", "CLASSMATE" }),
        ("neighbours", "Vizinhos", new HashSet<string>(StringComparer.Ordinal) { "VIZINHO", "VIZINHA", "VIZINHOS", "VIZINHAS", "NEIGHBOR", "NEIGHBOUR", "NEIGHBORS", "NEIGHBOURS" }),
        ("care", "Cuidado", new HashSet<string>(StringComparer.Ordinal) { "CUIDADOR", "CUIDADORA", "MEDICO", "MEDICA", "TERAPEUTA", "PSICOLOGO", "PSICOLOGA", "CARE", "CAREGIVER", "DOCTOR", "THERAPIST" }),
    ];

    // Kind words of the client (KIND_WORDS in memoryMapLabels.ts): the same kind written in Portuguese or English, singular or
    // plural, falls in one type group. A test reads the client file and fails when the two lists differ.
    public static readonly IReadOnlyDictionary<string, string[]> KindFamilies = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["pessoa"] = ["pessoa", "person", "people", "human", "man", "woman", "child", "user", "contact", "friend", "family", "relative", "colleague", "voce", "pessoas"],
        ["animal"] = ["animal", "pet", "dog", "cat", "bird", "horse", "fish", "creature", "animais"],
        ["projeto"] = ["projeto", "project", "task", "goal", "plan", "idea", "repository", "repo", "course", "study", "projetos"],
        ["lugar"] = ["lugar", "place", "location", "city", "town", "country", "region", "state", "address", "venue", "home", "house", "building", "street", "store", "shop", "restaurant", "park", "school", "office", "geo", "gpe", "loc", "fac", "lugares"],
        ["coisa"] = ["coisa", "thing", "object", "item", "device", "software", "app", "application", "service", "tool", "product", "vehicle", "car", "book", "document", "file", "account", "food", "drink", "medication", "medicine", "brand", "website", "concept", "topic", "skill", "hobby", "music", "movie", "song", "artwork", "media", "work", "misc", "coisas", "objeto", "objetos"],
        ["jogo"] = ["jogo", "game", "jogos", "games", "videogame", "videogames"],
        ["evento"] = ["evento", "event", "meeting", "trip", "travel", "party", "appointment", "holiday", "birthday", "occasion", "celebration", "eventos"],
        ["organizacao"] = ["organizacao", "organization", "organisation", "org", "company", "team", "group", "club", "band", "institution", "business", "employer", "community", "corporation", "agency", "union", "organizacoes"],
    };
    public static readonly IReadOnlyDictionary<string, string> KindGroupKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
["pessoa"] = "PERSON", ["animal"] = "PET", ["projeto"] = "PROJECT", ["lugar"] = "PLACE", ["coisa"] = "THING", ["jogo"] = "GAME", ["evento"] = "EVENT", ["organizacao"] = "ORGANIZATION"
    };
    private static readonly Dictionary<string, string> KindLookup = KindFamilies
        .SelectMany(f => f.Value.Select(word => (word, Key: KindGroupKeys[f.Key]))).ToDictionary(x => x.word, x => x.Key, StringComparer.Ordinal);

    // Same fold as the client's normalizeKind: accents out, lower case, letters only. A known word gives its family's key;
    // an unknown kind keeps its own words ("PLANT", "VIDEO_GAME" stays apart unless the list names it).
    public static string TypeKey(string type)
    {
        var folded = new string(string.Concat(Words(type)).ToLowerInvariant().Where(c => c is >= 'a' and <= 'z').ToArray());
        return KindLookup.TryGetValue(folded, out var key) ? key : string.Join('_', Words(type));
    }

    private static string BondCaption(string kind)
    {
        var known = BondVocabulary.FirstOrDefault(v => v.Kind == kind);
        return known.Kind is null ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind.Replace('_', ' ').ToLowerInvariant()) : known.Caption;
    }

    private static string TypeLabel(string type) =>
        TypeLabels.TryGetValue(type, out var label) ? label
        : Plural(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(type.ToLowerInvariant().Replace('_', ' ')));

    // The name of a group of things of a kind the words above do not list. Only the regular ending; a word that is already plural stays.
    private static string Plural(string word) => word.Length > 2 && "aeiouáéíóú".Contains(word[^1]) ? word + "s" : word;

    // Predicate or role words, accent-free and upper case: "FILHO_DE", "irmã" and "FRIEND_OF" are all understood.
    // A predicate without a vocabulary word keeps its own words as the kind: "MENTOR_OF" forms its own bond kind.
    private static string? KindOf(string text)
    {
        var words = Words(text);
        if (words.Count == 0) return null;
        var known = BondVocabulary.FirstOrDefault(v => words.Any(v.Words.Contains));
        return known.Kind ?? string.Join('_', words);
    }

    private static List<string> Words(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        return LetterRun.Matches(plain.ToString().ToUpperInvariant()).Select(m => m.Value).ToList();
    }

    // Community detection on the weighted graph. Louvain moves nodes in id order by modularity gain (resolution is the
    // null model), aggregates and repeats; then each community is split into its connected parts. Deterministic.
    private static class Communities
    {
        private const int MaxLevels = 10;
        private const int MaxPasses = 25;

        public static int[] Louvain(int n, IReadOnlyList<(int A, int B, double W)> edges, double resolution)
        {
            var map = Enumerable.Range(0, n).ToArray();
            var level = edges;
            var size = n;
            for (var depth = 0; depth < MaxLevels && size > 1; depth++)
            {
                var labels = Relabel(Move(size, level, resolution));
                var count = labels.Max() + 1;
                if (count == size) break;
                for (var i = 0; i < n; i++) map[i] = labels[map[i]];
                var merged = new Dictionary<(int, int), double>();
                foreach (var (a, b, w) in level)
                {
                    var key = labels[a] <= labels[b] ? (labels[a], labels[b]) : (labels[b], labels[a]);
                    merged[key] = merged.GetValueOrDefault(key) + w;
                }
                level = merged.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
                size = count;
            }
            return Split(n, edges, map);
        }

        // Weighted label propagation, as a comparison: each node takes the label with most weight around it.
        public static int[] LabelPropagation(int n, IReadOnlyList<(int A, int B, double W)> edges)
        {
            var adj = Adjacency(n, edges);
            var label = Enumerable.Range(0, n).ToArray();
            for (var pass = 0; pass < 2 * MaxPasses; pass++)
            {
                var changed = false;
                for (var i = 0; i < n; i++)
                {
                    if (adj[i].Count == 0) continue;
                    var score = new Dictionary<int, double>();
                    foreach (var (j, w) in adj[i]) score[label[j]] = score.GetValueOrDefault(label[j]) + w;
                    var best = score.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
                    if (best == label[i]) continue;
                    label[i] = best;
                    changed = true;
                }
                if (!changed) break;
            }
            return Relabel(label);
        }

        private static List<(int To, double W)>[] Adjacency(int n, IReadOnlyList<(int A, int B, double W)> edges)
        {
            var adj = Enumerable.Range(0, n).Select(_ => new List<(int To, double W)>()).ToArray();
            foreach (var (a, b, w) in edges)
                if (a != b) { adj[a].Add((b, w)); adj[b].Add((a, w)); }
            return adj;
        }

        // Adjacency in flat arrays: the neighbours of node i are To[Start[i]..Start[i + 1]] with weights W (self-loops left out).
        private sealed record Csr(int[] Start, int[] To, double[] W)
        {
            public static Csr From(int n, IReadOnlyList<(int A, int B, double W)> edges)
            {
                var start = new int[n + 1];
                foreach (var (a, b, _) in edges)
                    if (a != b) { start[a + 1]++; start[b + 1]++; }
                for (var i = 0; i < n; i++) start[i + 1] += start[i];
                var fill = (int[])start.Clone();
                var to = new int[start[n]];
                var w = new double[start[n]];
                foreach (var (a, b, weight) in edges)
                {
                    if (a == b) continue;
                    to[fill[a]] = b; w[fill[a]++] = weight;
                    to[fill[b]] = a; w[fill[b]++] = weight;
                }
                return new(start, to, w);
            }
        }

        // One Louvain level: local moving until no node improves the gain. Ties go to the smallest community id.
        private static int[] Move(int n, IReadOnlyList<(int A, int B, double W)> edges, double resolution)
        {
            var adj = Csr.From(n, edges);
            var k = new double[n];
            for (var i = 0; i < n; i++)
                for (var e = adj.Start[i]; e < adj.Start[i + 1]; e++) k[i] += adj.W[e];
            foreach (var (a, b, w) in edges)
                if (a == b) k[a] += 2 * w;
            var m2 = k.Sum();
            var community = Enumerable.Range(0, n).ToArray();
            if (m2 == 0) return community;
            var total = (double[])k.Clone();
            var links = new double[n];
            var touched = new List<int>();
            for (var pass = 0; pass < MaxPasses; pass++)
            {
                var moved = false;
                for (var i = 0; i < n; i++)
                {
                    var current = community[i];
                    touched.Clear();
                    for (var e = adj.Start[i]; e < adj.Start[i + 1]; e++)
                    {
                        var c = community[adj.To[e]];
                        if (links[c] == 0) touched.Add(c);
                        links[c] += adj.W[e];
                    }
                    total[current] -= k[i];
                    var best = current;
                    var bestGain = links[current] - resolution * k[i] * total[current] / m2;
                    touched.Sort();
                    foreach (var c in touched)
                    {
                        var gain = links[c] - resolution * k[i] * total[c] / m2;
                        if (gain > bestGain + 1e-12) { best = c; bestGain = gain; }
                    }
                    foreach (var c in touched) links[c] = 0;
                    total[best] += k[i];
                    community[i] = best;
                    moved |= best != current;
                }
                if (!moved) break;
            }
            return community;
        }

        private static int[] Split(int n, IReadOnlyList<(int A, int B, double W)> edges, int[] community)
        {
            var adj = Csr.From(n, edges);
            var part = Enumerable.Repeat(-1, n).ToArray();
            var next = 0;
            var queue = new Queue<int>();
            for (var start = 0; start < n; start++)
            {
                if (part[start] >= 0) continue;
                part[start] = next;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var u = queue.Dequeue();
                    for (var e = adj.Start[u]; e < adj.Start[u + 1]; e++)
                    {
                        var v = adj.To[e];
                        if (part[v] < 0 && community[v] == community[u]) { part[v] = next; queue.Enqueue(v); }
                    }
                }
                next++;
            }
            return part;
        }

        // Each hub takes the community that holds most of its weight; a hub linked to no partitioned node stays alone.
        public static int[] AttachHubs(int[] label, IReadOnlyList<(int A, int B, double W)> edges, bool[] hub)
        {
            var n = label.Length;
            var links = Enumerable.Range(0, n).Select(_ => new Dictionary<int, double>()).ToArray();
            foreach (var (a, b, w) in edges)
            {
                if (a == b) continue;
                if (hub[a] && !hub[b]) links[a][label[b]] = links[a].GetValueOrDefault(label[b]) + w;
                if (hub[b] && !hub[a]) links[b][label[a]] = links[b].GetValueOrDefault(label[a]) + w;
            }
            var result = label.Select((l, i) => hub[i] ? n + i : l).ToArray();
            for (var i = 0; i < n; i++)
                if (hub[i] && links[i].Count > 0)
                    result[i] = links[i].OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
            return Relabel(result);
        }

        // Labels renumbered by first appearance, so the result does not depend on the label values.
        private static int[] Relabel(int[] values)
        {
            var map = new Dictionary<int, int>();
            return values.Select(v =>
            {
                if (!map.TryGetValue(v, out var id)) { id = map.Count; map[v] = id; }
                return id;
            }).ToArray();
        }
    }

    private sealed class Graph
    {
        private readonly Dictionary<Guid, Dictionary<Guid, double>> weight = [];
        private readonly Dictionary<Guid, double> total = [];
        private readonly List<(Guid[] Others, DateOnly Day, double Weight)> claims = [];
        private readonly Dictionary<Guid, List<int>> claimsOf = [];

        public int ClaimCount { get; }

        public Graph(IReadOnlyList<Claim> claimList, IReadOnlyList<Bond> bonds, IReadOnlySet<Guid> owners)
        {
            ClaimCount = claimList.Count;
            var pairs = new HashSet<(Guid, Guid)>();
            foreach (var claim in claimList)
            {
                // The owner is taken out before anything is measured: a node linked to everything blurs every measure.
                var all = claim.Participants.Select(p => p.Entity).Distinct().ToArray();
                var others = all.Where(id => !owners.Contains(id)).OrderBy(id => id).ToArray();
                var index = claims.Count;
                claims.Add((others, DateOnly.FromDateTime(claim.First.UtcDateTime), claim.Weight));
                foreach (var id in others)
                {
                    if (!claimsOf.TryGetValue(id, out var list)) claimsOf[id] = list = [];
                    list.Add(index);
                }
                if (others.Length > MaxPairParticipants) continue;
                // A claim is worth weight/(participants - 1) to each pair of its non-owner participants.
                for (var i = 0; i < others.Length; i++)
                    for (var j = i + 1; j < others.Length; j++)
                    {
                        Add(others[i], others[j], claim.Weight / (all.Length - 1));
                        pairs.Add(Key(others[i], others[j]));
                    }
            }
            // A link adds one claim only where no shared claim already supports the pair; repeats add nothing.
            foreach (var bond in bonds)
            {
                if (bond.Subject == bond.Object || owners.Contains(bond.Subject) || owners.Contains(bond.Object)) continue;
                if (pairs.Add(Key(bond.Subject, bond.Object))) Add(bond.Subject, bond.Object, 1.0);
            }
        }

        public double Total(Guid id) => total.GetValueOrDefault(id);

        public IEnumerable<Guid> Nodes => weight.Keys.Union(claimsOf.Keys);

        public IEnumerable<(Guid A, Guid B, double W)> Edges() =>
            weight.SelectMany(a => a.Value.Where(b => a.Key.CompareTo(b.Key) < 0).Select(b => (a.Key, b.Key, b.Value)));

        public IEnumerable<(Guid Neighbour, double Weight)> Neighbours(Guid id) =>
            weight.TryGetValue(id, out var d) ? d.Select(kv => (kv.Key, kv.Value)) : [];

        // Satellite: a neighbour whose links are mostly (at least half of its weight) with this entity.
        public HashSet<Guid> Satellites(Guid id) =>
            Neighbours(id).Where(n => n.Weight >= 0.5 * Total(n.Neighbour)).Select(n => n.Neighbour).ToHashSet();

        public double Share(Guid id, ISet<Guid> set) =>
            Total(id) == 0 ? 0 : Neighbours(id).Where(n => set.Contains(n.Neighbour)).Sum(n => n.Weight) / Total(id);

        public Dictionary<Guid, Measure> Measures() => claimsOf.Keys.ToDictionary(id => id, MeasureOf);

        // score = sqrt(own * days) + 0.5 * satellites; own = weight of the claims whose non-owner participants are this entity or its satellites.
        private Measure MeasureOf(Guid id)
        {
            var satellites = Satellites(id);
            var days = new HashSet<DateOnly>();
            var own = 0.0;
            foreach (var index in claimsOf[id])
            {
                var (others, day, weight) = claims[index];
                if (!others.All(o => o == id || satellites.Contains(o))) continue;
                own += weight;
                days.Add(day);
            }
            return new(Math.Sqrt(own * days.Count) + 0.5 * satellites.Count, own >= MinOwn && days.Count >= MinDays);
        }


        private void Add(Guid a, Guid b, double w)
        {
            Bump(a, b, w); Bump(b, a, w);
            total[a] = Total(a) + w; total[b] = Total(b) + w;
        }

        private void Bump(Guid a, Guid b, double w)
        {
            if (!weight.TryGetValue(a, out var d)) weight[a] = d = [];
            d[b] = d.GetValueOrDefault(b) + w;
        }

        private static (Guid, Guid) Key(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);
    }

    private readonly record struct Measure(double Score, bool Eligible);
}
