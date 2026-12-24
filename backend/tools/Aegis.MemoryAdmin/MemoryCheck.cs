// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;

namespace Aegis.MemoryAdmin;

public sealed record MemoryCheckData(IReadOnlyList<MemoryRecord> Records, IReadOnlyList<MemoryParticipant> Participants,
    IReadOnlyList<MemoryEntity> Entities, IReadOnlyList<(MemoryEntity Entity, string Name)> Names, IReadOnlyList<MemoryRelation> Relations,
    IReadOnlyList<MemoryRelationEvidence> RelationEvidence, IReadOnlyList<MemoryClaimLink> Links, IReadOnlyList<MemoryEvidence> Evidence,
    IReadOnlyDictionary<Guid, string> Messages);

// For relation_without_support the ClaimId is the relation's id, and Related lists the claims that support it.
public sealed record MemoryCheckFinding(string Kind, Guid ClaimId, IReadOnlyList<Guid> Related);

// Read-only checks over active claims. Pure: the caller loads the rows; nothing here touches the database or a model.
public static class MemoryCheck
{
    public static readonly string[] Kinds =
    [
        "name_without_participant", "name_with_pending", "capitalized_with_pending", "participant_contradicts_name", "future_as_fact",
        "intention_ended_without_outcome", "relation_without_support", "duplicate_claims", "two_active_versions", "near_duplicates",
    ];

    public static IReadOnlyList<MemoryCheckFinding> Run(MemoryCheckData data, DateTimeOffset now)
    {
        var byId = data.Entities.ToDictionary(e => e.Id);
        var parts = data.Participants.GroupBy(p => p.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
        var records = data.Records.ToDictionary(r => r.Id);
        var owners = data.Entities.Where(e => e.IsOwner).Select(e => e.Id).ToHashSet();
        var findings = new List<MemoryCheckFinding>();
        var seen = new HashSet<string>();
        void Add(string kind, Guid id, IEnumerable<Guid> related) => findings.Add(new(kind, id, related.ToList()));

        // A merged entity is the same person as its target: the chain is followed to the last one.
        Guid Root(Guid id)
        {
            var visited = new HashSet<Guid>();
            while (byId.TryGetValue(id, out var entity) && entity.MergedIntoId is { } next && visited.Add(id)) id = next;
            return id;
        }
        IReadOnlyList<MemoryParticipant> Parts(Guid claimId) => parts.TryGetValue(claimId, out var list) ? list : new List<MemoryParticipant>();
        HashSet<Guid> Linked(Guid claimId) => Parts(claimId).Where(p => p.EntityId is not null).Select(p => Root(p.EntityId!.Value)).ToHashSet();

        var active = data.Records.Where(r => r.Status == MemoryStatus.Active).OrderBy(r => r.Id).ToList();
        var closingTargets = data.Links.Where(l => l.Effect is MemoryClaimEffect.Realizes or MemoryClaimEffect.RealizesOtherWay
            or MemoryClaimEffect.Replaces or MemoryClaimEffect.Abandons).Select(l => l.TargetClaimId).ToHashSet();
        var closedLineages = data.Records.Where(r => closingTargets.Contains(r.Id)).Select(r => r.LineageId).ToHashSet();

        foreach (var claim in active)
        {
            var linked = Linked(claim.Id);
            var mine = Parts(claim.Id);
            var pending = mine.Any(p => p.Link == MemoryParticipantLink.Pending);

            // A name in the text proves participation only when it is not the owner's: the owner is never a finding.
            var stray = MemoryClaimRetriever.UnambiguousMentions(data.Names, claim.Content)
                .Where(e => !owners.Contains(Root(e.Id)) && !linked.Contains(Root(e.Id))).Select(e => e.Id).ToList();
            if (stray.Count > 0) Add(pending ? "name_with_pending" : "name_without_participant", claim.Id, stray);

            if (mine.Any(p => p.Link == MemoryParticipantLink.Pending && (p.Mention is null || !Regex.IsMatch(p.Mention, @"\p{Lu}"))))
            {
                var known = new HashSet<string>();
                foreach (var (entity, name) in data.Names)
                    if (owners.Contains(Root(entity.Id)) || linked.Contains(Root(entity.Id))) known.UnionWith(Words(name));
                foreach (var p in mine)
                {
                    if (p.Mention is not null) known.UnionWith(Words(p.Mention));
                    if (p.SupportMessageId is { } message && data.Messages.TryGetValue(message, out var text)) known.UnionWith(Words(text));
                }
                if (CapitalizedWords(claim.Content).Any(w => !known.Contains(Fold(w)))) Add("capitalized_with_pending", claim.Id, []);
            }

            // The first name of a linked participant may appear in the text only inside another entity's full name.
            var folded = Fold(claim.Content);
            var contradicting = new List<Guid>();
            foreach (var p in mine.Where(x => x.EntityId is not null && x.Link != MemoryParticipantLink.Pending))
            {
                if (!byId.TryGetValue(p.EntityId!.Value, out var entity)) continue;
                var first = Words(entity.CanonicalName).FirstOrDefault();
                if (first is null || first.Length < 2 || !Word(folded, first)) continue;
                // Said by the name of its own, with or without what tells homonyms apart, it contradicts nothing.
                if (data.Names.Any(x => Root(x.Entity.Id) == Root(entity.Id) && Word(folded, Fold(x.Name.Split('(')[0].Trim())))) continue;
                var rest = folded;
                foreach (var (other, name) in data.Names)
                {
                    var fullName = Fold(name);
                    if (other.EntityType == entity.EntityType && !linked.Contains(Root(other.Id)) && Words(name).Count() > 1 && Word(fullName, first)) rest = rest.Replace(fullName, " ");
                }
                if (!Word(rest, first)) contradicting.Add(entity.Id);
            }
            if (contradicting.Count > 0) Add("participant_contradicts_name", claim.Id, contradicting);

            if (claim.Mode == MemoryMode.Actual && claim.ValidFrom > now) Add("future_as_fact", claim.Id, []);
            if (claim.Mode == MemoryMode.Intended && claim.ValidUntil < now && !closedLineages.Contains(claim.LineageId))
                Add("intention_ended_without_outcome", claim.Id, []);
        }

        var evidenceOf = data.RelationEvidence.GroupBy(e => e.RelationId).ToDictionary(g => g.Key, g => g.Select(e => e.MemoryId).Distinct().ToList());
        foreach (var relation in data.Relations.Where(r => r.Status == MemoryStatus.Active))
        {
            var support = evidenceOf.GetValueOrDefault(relation.Id) ?? new List<Guid>();
            var live = support.Where(id => records.TryGetValue(id, out var c) && c.Status == MemoryStatus.Active).ToList();
            var liveEnds = live.SelectMany(id => Linked(id)).ToHashSet();
            if (live.Count == 0 || !liveEnds.Contains(Root(relation.SubjectEntityId)) || !liveEnds.Contains(Root(relation.ObjectEntityId)))
                Add("relation_without_support", relation.Id, live.Count == 0 ? support : live);
        }

        void AddGroup(string kind, List<MemoryRecord> group)
        {
            var ids = group.Select(r => r.Id).OrderBy(x => x).ToList();
            if (seen.Add(kind + ":" + string.Join(",", ids))) Add(kind, ids[0], ids.Skip(1));
        }
        string ResolvedSet(MemoryRecord r) => string.Join(",", Parts(r.Id).Where(p => p.Link == MemoryParticipantLink.Resolved && p.EntityId is not null)
            .Select(p => Root(p.EntityId!.Value)).Distinct().OrderBy(x => x));
        foreach (var group in active.GroupBy(r => r.ContentHash).Where(g => g.Count() > 1)) AddGroup("duplicate_claims", group.ToList());
        foreach (var group in active.GroupBy(r => (MemoryText.Normalize(r.Content, MemoryText.MaxContentLength), ResolvedSet(r))).Where(g => g.Count() > 1))
            AddGroup("duplicate_claims", group.ToList());
        foreach (var group in active.GroupBy(r => r.LineageId ?? r.Id).Where(g => g.Count() > 1)) AddGroup("two_active_versions", group.ToList());

        // Candidates for human review only: same source message, same entities and mode, and similar words.
        var pairs = new HashSet<string>();
        var claimsByMessage = data.Evidence.Where(e => e.SourceMessageId is not null && records.TryGetValue(e.MemoryId, out var c) && c.Status == MemoryStatus.Active)
            .Select(e => (Message: e.SourceMessageId!.Value, Claim: e.MemoryId)).Distinct().GroupBy(x => x.Message);
        foreach (var group in claimsByMessage)
        {
            var same = group.Select(x => records[x.Claim]).OrderBy(r => r.Id).ToList();
            for (var i = 0; i < same.Count; i++)
                for (var j = i + 1; j < same.Count; j++)
                {
                    var (a, b) = (same[i], same[j]);
                    if (a.Mode != b.Mode || !Linked(a.Id).SetEquals(Linked(b.Id))) continue;
                    if (Similar(MemoryQueryTerms.Stems(a.Content), MemoryQueryTerms.Stems(b.Content)) && pairs.Add($"{a.Id}|{b.Id}"))
                        Add("near_duplicates", a.Id, [b.Id]);
                }
        }
        return findings;
    }

    // Jaccard of the stems is at least 0.6 (3/5 written without division).
    private static bool Similar(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        var shared = a.Intersect(b).Count();
        var union = a.Count + b.Count - shared;
        return union > 0 && 5 * shared >= 3 * union;
    }

    private static bool Word(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])");

    // Capitalized words that do not open a sentence.
    private static IEnumerable<string> CapitalizedWords(string text) =>
        Regex.Matches(text, @"(?<=[^\s.!?]\s+)\p{Lu}[\p{L}\p{N}]*").Select(m => m.Value);

    private static IEnumerable<string> Words(string text) => Regex.Matches(Fold(text), @"[\p{L}\p{N}]+").Select(m => m.Value);

    // Same folding as the retriever: case and diacritics only.
    private static string Fold(string value) => new string(value.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
}
