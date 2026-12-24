// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

// memory_update on the claims path: the owner's correction of who, what, when and how certain.
public sealed record MemoryClaimPerson(string Name, Guid? EntityId, string? Role);

public sealed record MemoryClaimCorrectionInput(IReadOnlyList<MemoryClaimPerson>? People, DateTimeOffset? ValidFrom, DateTimeOffset? ValidUntil,
    MemoryMode? Mode, MemoryCertainty? Certainty, string? TimeText, string? Condition, bool Update, string? ReportedBy, MemoryBasis? Basis);

public sealed record MemoryIdentityCandidate(Guid EntityId, string Name, string? Type, string? Fact);

// An entity that leaves a claim: the text gets the new name, and relations that ended on it move to the newcomer.
public sealed record MemoryClaimSwap(Guid? FromEntityId, string? FromName, Guid ToEntityId, string ToName);

public sealed record MemoryClaimRevision(MemoryRecord Record, int RelationsKept, int RelationsDropped);

public sealed record MemoryClaimPersonView(string Name, string Link, string Role);

// Status: corrected, unchanged or ambiguous (nothing written; Candidates says which entity the owner must pick).
public sealed record MemoryClaimCorrectionResult(string Status, MemoryRecord Before, MemoryRecord Memory,
    IReadOnlyList<MemoryClaimPersonView> BeforePeople, IReadOnlyList<MemoryClaimPersonView> AfterPeople, IReadOnlyList<string> Changed,
    int RelationsKept, int RelationsDropped, IReadOnlyList<MemoryRecord> Related, IReadOnlyList<MemoryIdentityCandidate> Candidates);

// Pure rules of the correction: names, swaps and participant reconciliation. Storage stays in the callers.
public static class MemoryClaimCorrection
{
    // "Lia (prima da Rute)" has the base "Lia"; a bare name matches the bare entity and its qualified homonyms.
    public static string Base(string normalized) => Regex.Replace(normalized, @"\s*\([^()]*\)$", "").Trim();

    public static bool Named(string normalizedName, string normalizedWanted) =>
        Base(normalizedWanted) == normalizedWanted ? Base(normalizedName) == normalizedWanted : normalizedName == normalizedWanted;

    public static IReadOnlyList<MemoryEntity> Matching(IReadOnlyList<(MemoryEntity Entity, string Name)> names, string person)
    {
        var wanted = MemoryText.Normalize(person, 200);
        return names.Where(x => !x.Entity.IsOwner && x.Entity.MergedIntoId is null && Named(MemoryText.Normalize(x.Name, 200), wanted))
            .Select(x => x.Entity).DistinctBy(e => e.Id).ToArray();
    }

    // Entities the text names that share a bare name ("Rute" and "Rute (prima)"): the owner must choose one.
    public static IReadOnlyList<MemoryEntity> Homonyms(IReadOnlyList<(MemoryEntity Entity, string Name)> names, string text)
    {
        var normalized = MemoryText.Normalize(text, MemoryText.MaxContentLength);
        var found = names.Where(x => !x.Entity.IsOwner && x.Entity.MergedIntoId is null && Mentions(normalized, MemoryText.Normalize(x.Name, 200)))
            .Select(x => x.Entity).DistinctBy(e => e.Id).ToArray();
        return found.GroupBy(e => Base(e.NormalizedName)).Where(g => g.Count() > 1).SelectMany(g => g).ToArray();
    }

    // A mention is contextual ("a prima") when it does not carry the name of the entity that left.
    public static bool Contextual(string? mention, string? entityName) =>
        mention is null || entityName is null || !MemoryText.Normalize(mention, 200).Contains(MemoryText.Normalize(entityName, 200), StringComparison.Ordinal);

    // The old text with each swapped name replaced equals the new text: only who changed, not what was said.
    public static bool SameAfterSwaps(string oldText, string newText, IEnumerable<MemoryClaimSwap> swaps)
    {
        var text = MemoryText.Normalize(oldText, MemoryText.MaxContentLength);
        foreach (var swap in swaps.Where(s => s.FromName is not null))
        {
            var to = MemoryText.Normalize(swap.ToName, 200);
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(MemoryText.Normalize(swap.FromName!, 200))}(?!\w)", _ => to);
        }
        return text == MemoryText.Normalize(newText, MemoryText.MaxContentLength);
    }

    // Rows of the new version: the kept ones plus the newcomers. A one-for-one change hands role, mention, quote and support to the newcomer.
    public static (List<MemoryParticipant> Rows, List<MemoryClaimSwap> Swaps) Reconcile(IReadOnlyList<MemoryParticipant> kept,
        IReadOnlyList<MemoryParticipant> dropped, IReadOnlyList<(MemoryEntity Entity, string? Role)> added,
        IReadOnlyDictionary<Guid, string> names, DateTimeOffset now)
    {
        var rows = kept.ToList();
        var swaps = new List<MemoryClaimSwap>();
        if (added.Count == 1 && dropped.Count == 1)
        {
            var from = dropped[0];
            var to = added[0].Entity;
            // A pending person has no name to leave behind, so his mention is kept as the trace of what was said.
            var leftName = from.EntityId is { } fromId && names.TryGetValue(fromId, out var known) ? known : null;
            var mention = Contextual(from.Mention, leftName) ? from.Mention : to.CanonicalName;
            rows.Add(new MemoryParticipant(Guid.Empty, to.Id, added[0].Role ?? from.Role, mention, from.Quote, from.SupportMessageId, MemoryParticipantLink.Resolved, now));
            swaps.Add(new MemoryClaimSwap(from.EntityId, leftName ?? from.Mention, to.Id, to.CanonicalName));
        }
        else
            rows.AddRange(added.Select(a => new MemoryParticipant(Guid.Empty, a.Entity.Id, a.Role ?? "citado", a.Entity.CanonicalName, null, null,
                MemoryParticipantLink.Resolved, now)));
        return (rows, swaps);
    }

    private static bool Mentions(string text, string name) => Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)");
}
