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
    public const int MaxEntityGroups = 8;
    public const int MaxTypeGroups = 6;
    public const int MaxGroupsPerEntity = 3;
    public const int MinOwn = 5;
    public const int MinDays = 3;
    public const int MinRelationMembers = 4;
    public const int MinTypeMembers = 6;
    // A claim with more participants than this makes no pairs (3 000 people would be 4.5 million); it still counts as a fact of each.
    public const int MaxPairParticipants = 12;
    // Score thresholds: tuned with the synthetic sets only (tests), never with one real memory.
    public const double High = 4.0;
    public const double Low = 0.7 * High;

    // Told = LastConfirmedAt ?? CreatedAt. Key = claim identity, so repeated evidence of one claim counts once.
    // Weight: 1 for Actual, Firm or Stated (or legacy), 0.5 for Intended, Tentative, Impression or Reported.
    public sealed record Claim(Guid Id, string Key, DateTimeOffset Told, bool Current, IReadOnlyList<(Guid Entity, string Role)> Participants, double Weight = 1.0);
    public sealed record Bond(Guid Subject, Guid Object, string Predicate, DateTimeOffset CreatedAt, bool Current, double Weight = 1.0);
    public sealed record Entity(Guid Id, string Name, string? Type);
    public sealed record Result(IReadOnlyList<MemoryMapGroup> Groups, IReadOnlyDictionary<Guid, string> PrimaryKey);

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
    private static readonly HashSet<string> FriendWords = new(StringComparer.Ordinal) { "AMIGO", "AMIGA", "AMIGOS", "AMIGAS", "FRIEND", "FRIENDS" };
    // Captions only for the known kinds; other types get their own name in title case.
    private static readonly Dictionary<string, string> TypeLabels = new(StringComparer.Ordinal)
    {
        ["PERSON"] = "Pessoas", ["PLACE"] = "Lugares", ["THING"] = "Coisas", ["PROJECT"] = "Projetos",
        ["EVENT"] = "Eventos", ["PET"] = "Animais",
    };

    public static Result Build(IReadOnlyList<Claim> claimInput, IReadOnlyList<Bond> bondInput, IReadOnlyList<Entity> entityInput,
        IReadOnlySet<Guid> owners, DateTimeOffset now)
    {
        // Sorting first makes every sum and tie independent of the order the caller used.
        var claims = claimInput.GroupBy(c => c.Key, StringComparer.Ordinal)
            .Select(g => g.OrderBy(c => c.Told).ThenBy(c => c.Id).First())
            .OrderBy(c => c.Id).ToArray();
        var bonds = bondInput.OrderBy(b => b.Subject).ThenBy(b => b.Object).ThenBy(b => b.Predicate, StringComparer.Ordinal).ToArray();
        var entities = entityInput.Where(e => !owners.Contains(e.Id)).OrderBy(e => e.Id).ToArray();
        var byId = entities.ToDictionary(e => e.Id);

        var checkpoint = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var before = new Graph(claims.Where(c => c.Told < checkpoint).ToArray(), bonds.Where(b => b.CreatedAt < checkpoint).ToArray(), owners);
        var current = new Graph(claims, bonds, owners);

        // An anchor promoted at the checkpoint stays while its score is at least Low; a new one needs High.
        var previous = before.ClaimCount < MinClaimsForEntityGroups ? new List<Guid>() : before.Measures()
            .Where(kv => kv.Value.Eligible && kv.Value.Score >= High)
            .OrderByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Key).Select(kv => kv.Key).ToList();
        var anchors = new List<Guid>();
        if (current.ClaimCount >= MinClaimsForEntityGroups)
        {
            var rank = previous.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            var scores = current.Measures();
            anchors = scores
                .Where(kv => byId.ContainsKey(kv.Key) && (kv.Value.Eligible && kv.Value.Score >= High) || (rank.ContainsKey(kv.Key) && kv.Value.Score >= Low))
                .OrderBy(kv => rank.TryGetValue(kv.Key, out var r) ? r : int.MaxValue)
                .ThenByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Key)
                .Select(kv => kv.Key).Take(MaxEntityGroups).ToList();
        }

        // Members: the anchor, its satellites, and neighbours with a quarter of their weight on it.
        var members = new List<HashSet<Guid>>();
        foreach (var anchor in anchors)
        {
            var set = current.Satellites(anchor);
            set.Add(anchor);
            foreach (var (neighbour, weight) in current.Neighbours(anchor))
                if (weight >= 0.25 * current.Total(neighbour)) set.Add(neighbour);
            members.Add(set);
        }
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

        // Relation groups: people with the same kind of current bond with the owner, family before friends.
        var kindOf = new Dictionary<Guid, string>();
        void Record(Guid person, string? kind)
        {
            if (kind is null || !byId.ContainsKey(person)) return;
            if (!kindOf.TryGetValue(person, out var known) || PreferKind(kind, known)) kindOf[person] = kind;
        }
        foreach (var bond in bonds)
        {
            if (!bond.Current || bond.Weight < 1 || owners.Contains(bond.Subject) == owners.Contains(bond.Object)) continue;
            Record(owners.Contains(bond.Subject) ? bond.Object : bond.Subject, KindOf(bond.Predicate));
        }
        // A bond from a claim counts only when the claim has exactly two people: the owner and that person.
        foreach (var claim in claims.Where(c => c.Current && c.Weight >= 1 && c.Participants.Select(p => p.Entity).Distinct().Count() == 2))
            if (claim.Participants.Any(p => owners.Contains(p.Entity)))
                foreach (var (entity, role) in claim.Participants)
                    if (!owners.Contains(entity)) Record(entity, KindOf(role));
        var relationGroups = kindOf.Values.Distinct().ToList()
            .Select(kind => (Kind: kind, Members: entities.Where(e => kindOf.TryGetValue(e.Id, out var k) && k == kind).Select(e => e.Id).ToList()))
            .Where(r => r.Members.Count >= MinRelationMembers)
            .OrderBy(r => KindRank(r.Kind)).ThenBy(r => r.Kind, StringComparer.Ordinal).ToList();

        // Type groups: the same EntityType, counted among the entities that are not anchors.
        var anchorSet = anchors.ToHashSet();
        var typeGroups = entities.Where(e => e.Type is not null && !anchorSet.Contains(e.Id))
            .GroupBy(e => TypeKey(e.Type!), StringComparer.Ordinal)
            .Where(g => g.Count() >= MinTypeMembers)
            .Select(g => (Type: g.Key, Members: g.Select(e => e.Id).ToList()))
            .OrderByDescending(g => g.Members.Count).ThenBy(g => g.Type, StringComparer.Ordinal)
            .Take(MaxTypeGroups).ToList();

        var groups = new List<MemoryMapGroup>();
        var primary = new Dictionary<Guid, string>();
        for (var g = 0; g < anchors.Count; g++)
        {
            var key = $"e:{anchors[g]:D}";
            groups.Add(new(key, "entity", anchors[g], byId[anchors[g]].Name, members[g].OrderBy(id => id).ToArray()));
            primary[anchors[g]] = key;
        }
        foreach (var (kind, people) in relationGroups)
            groups.Add(new($"b:{kind}", "bond", null, BondCaption(kind), people));
        foreach (var t in typeGroups)
            groups.Add(new($"t:{t.Type}", "type", null, TypeLabel(t.Type), t.Members));

        // Each other entity sits where most of its weight goes among the groups it belongs to, else relation, else type.
        foreach (var entity in entities)
        {
            if (primary.ContainsKey(entity.Id)) continue;
            var best = (Group: -1, Share: -1.0);
            for (var g = 0; g < anchors.Count; g++)
            {
                if (!members[g].Contains(entity.Id)) continue;
                var share = current.Share(entity.Id, members[g]);
                if (share > best.Share) best = (g, share);
            }
            if (best.Group >= 0) { primary[entity.Id] = $"e:{anchors[best.Group]:D}"; continue; }
            if (kindOf.TryGetValue(entity.Id, out var kind) && relationGroups.Any(r => r.Kind == kind)) { primary[entity.Id] = $"b:{kind}"; continue; }
            if (entity.Type is { } type && typeGroups.Any(t => t.Type == TypeKey(type))) primary[entity.Id] = $"t:{TypeKey(type)}";
        }
        return new(groups, primary);
    }

    // Bond kinds from the small vocabulary come first; any other predicate forms its own kind.
    private static readonly (string Kind, string Caption, HashSet<string> Words)[] BondVocabulary =
    [
        ("family", "Família", FamilyWords),
        ("friends", "Amigos", FriendWords),
        ("partner", "Parceiros", new(StringComparer.Ordinal) { "PARCEIRO", "PARCEIRA", "NAMORADO", "NAMORADA", "PARTNER", "LOVER", "BOYFRIEND", "GIRLFRIEND" }),
        ("work", "Trabalho", new(StringComparer.Ordinal) { "TRABALHO", "COLEGA", "CHEFE", "EMPREGADOR", "EMPREGADA", "EMPREGADO", "CLIENTE", "SOCIO", "SOCIA", "WORK", "COLLEAGUE", "BOSS", "EMPLOYER", "CLIENT" }),
        ("study", "Estudo", new(StringComparer.Ordinal) { "ESTUDA", "ESTUDANTE", "ALUNO", "ALUNA", "PROFESSOR", "PROFESSORA", "TURMA", "STUDY", "STUDENT", "TEACHER", "CLASSMATE" }),
        ("neighbours", "Vizinhos", new(StringComparer.Ordinal) { "VIZINHO", "VIZINHA", "VIZINHOS", "VIZINHAS", "NEIGHBOR", "NEIGHBOUR", "NEIGHBORS", "NEIGHBOURS" }),
        ("care", "Cuidado", new(StringComparer.Ordinal) { "CUIDADOR", "CUIDADORA", "MEDICO", "MEDICA", "TERAPEUTA", "PSICOLOGO", "PSICOLOGA", "CARE", "CAREGIVER", "DOCTOR", "THERAPIST" }),
    ];

    // Type words written in two ways (Portuguese, English, plural) share one key, so they fall in one group.
    private static readonly Dictionary<string, string> TypeSynonyms = new(StringComparer.Ordinal)
    {
        ["JOGO"] = "GAME", ["JOGOS"] = "GAME", ["GAMES"] = "GAME", ["VIDEO_GAME"] = "GAME", ["VIDEOGAME"] = "GAME",
        ["PESSOA"] = "PERSON", ["PESSOAS"] = "PERSON", ["PEOPLE"] = "PERSON", ["HUMAN"] = "PERSON",
        ["LUGAR"] = "PLACE", ["LUGARES"] = "PLACE",
        ["COISA"] = "THING", ["COISAS"] = "THING", ["OBJECT"] = "THING", ["OBJETO"] = "THING",
        ["PROJETO"] = "PROJECT", ["PROJETOS"] = "PROJECT",
        ["EVENTO"] = "EVENT", ["EVENTOS"] = "EVENT",
        ["ANIMAL"] = "PET", ["ANIMAIS"] = "PET",
    };

    private static string TypeKey(string type)
    {
        var key = string.Join('_', Words(type));
        return TypeSynonyms.GetValueOrDefault(key, key);
    }

    private static int KindRank(string kind)
    {
        var rank = Array.FindIndex(BondVocabulary, v => v.Kind == kind);
        return rank < 0 ? BondVocabulary.Length : rank;
    }

    private static bool PreferKind(string kind, string known) =>
        KindRank(kind) < KindRank(known) || KindRank(kind) == KindRank(known) && string.CompareOrdinal(kind, known) < 0;

    private static string BondCaption(string kind)
    {
        var known = BondVocabulary.FirstOrDefault(v => v.Kind == kind);
        return known.Kind is null ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind.Replace('_', ' ').ToLowerInvariant()) : known.Caption;
    }

    private static string TypeLabel(string type) =>
        TypeLabels.TryGetValue(type, out var label) ? label
        : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(type.ToLowerInvariant().Replace('_', ' '));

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
                claims.Add((others, DateOnly.FromDateTime(claim.Told.UtcDateTime), claim.Weight));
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

        public IEnumerable<(Guid Neighbour, double Weight)> Neighbours(Guid id) =>
            weight.TryGetValue(id, out var d) ? d.Select(kv => (kv.Key, kv.Value)) : [];

        // Satellite: a neighbour whose links are mostly (at least half of its weight) with this entity.
        public HashSet<Guid> Satellites(Guid id) =>
            Neighbours(id).Where(n => n.Weight >= 0.5 * Total(n.Neighbour)).Select(n => n.Neighbour).ToHashSet();

        public double Share(Guid id, ISet<Guid> set) =>
            Total(id) == 0 ? 0 : Neighbours(id).Where(n => set.Contains(n.Neighbour)).Sum(n => n.Weight) / Total(id);

        public Dictionary<Guid, Measure> Measures() => claimsOf.Keys.ToDictionary(id => id, MeasureOf);

        // score = sqrt(own * days) + 0.5 * satellites; own = claims whose non-owner participants are this entity or its satellites.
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

        private double Weight(Guid a, Guid b) => weight.TryGetValue(a, out var d) && d.TryGetValue(b, out var w) ? w : 0;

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
