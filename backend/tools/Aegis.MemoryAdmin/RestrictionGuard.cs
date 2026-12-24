// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

// What the owner restricted or forgot after the run is not undone by a revert: a row that would bring it back stays as it is.
// "After the run" is read from the ledger, not from clocks: restrictions and message exclusions that the first block did not see.
public sealed class RestrictionGuard
{
    private readonly AegisDbContext db;
    private readonly IReadOnlyList<MemoryRestriction> restrictions;
    private readonly HashSet<Guid> excludedMessages;
    private readonly Dictionary<Guid, HashSet<Guid>> ledgerParticipants;
    private readonly Dictionary<Guid, List<DateTimeOffset>> ledgerEvidence;
    private readonly MemoryClaimStore store;

    private RestrictionGuard(AegisDbContext db, IReadOnlyList<MemoryRestriction> restrictions, HashSet<Guid> excludedMessages,
        Dictionary<Guid, HashSet<Guid>> ledgerParticipants, Dictionary<Guid, List<DateTimeOffset>> ledgerEvidence)
    {
        this.db = db; this.restrictions = restrictions; this.excludedMessages = excludedMessages;
        this.ledgerParticipants = ledgerParticipants; this.ledgerEvidence = ledgerEvidence; store = new MemoryClaimStore(db);
    }

    public static async Task<RestrictionGuard> LoadAsync(AegisDbContext db, IReadOnlyList<LedgerEntry> entries, LedgerContext? baseline, CancellationToken ct)
    {
        // Rows the run itself inserted belong to it; without a baseline every restriction counts as later work.
        var known = new HashSet<string>(baseline?.Restrictions ?? [], StringComparer.Ordinal);
        known.UnionWith(entries.Where(e => e.Table == "memory_restrictions" && e.Op == LedgerOp.Inserted).Select(e => e.Key));
        var knownMessages = new HashSet<string>(baseline?.Exclusions ?? [], StringComparer.Ordinal);
        knownMessages.UnionWith(entries.Where(e => e.Table == "memory_context_exclusions" && e.Op == LedgerOp.Inserted).Select(e => e.Key));
        var later = (await db.MemoryRestrictions.AsNoTracking().ToListAsync(ct))
            .Where(r => r.Kind is MemoryRestrictionKind.DoNotLearn or MemoryRestrictionKind.ForgetLimit && !known.Contains($"[\"{r.Id}\"]")).ToList();
        var excluded = (await db.MemoryContextExclusions.AsNoTracking().Select(x => x.MessageId).ToListAsync(ct))
            .Where(m => !knownMessages.Contains($"[\"{m}\"]")).ToHashSet();

        var participants = new Dictionary<Guid, HashSet<Guid>>();
        var evidence = new Dictionary<Guid, List<DateTimeOffset>>();
        foreach (var e in entries)
        {
            var image = e.Before ?? e.After;
            if (image is null) continue;
            using var document = JsonDocument.Parse(image);
            var root = document.RootElement;
            if (e.Table == "memory_participants" && root.TryGetProperty("EntityId", out var entity) && entity.ValueKind == JsonValueKind.String)
                Add(participants, root.GetProperty("ClaimId").GetGuid(), entity.GetGuid());
            if (e.Table == "memory_evidence")
                (evidence.TryGetValue(root.GetProperty("MemoryId").GetGuid(), out var list) ? list : evidence[root.GetProperty("MemoryId").GetGuid()] = [])
                    .Add(root.GetProperty("ObservedAt").GetDateTimeOffset());
        }
        return new RestrictionGuard(db, later, excluded, participants, evidence);
    }

    private static void Add(Dictionary<Guid, HashSet<Guid>> map, Guid key, Guid value) =>
        (map.TryGetValue(key, out var set) ? set : map[key] = []).Add(value);

    // A reason when writing this image would bring back something forgotten or restricted later; null when it is free to come back.
    public async Task<string?> ProblemAsync(string table, string image, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(image);
        var root = document.RootElement;
        Guid? G(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetGuid() : null;
        if (table == "memory_evidence" && G("SourceMessageId") is { } message && excludedMessages.Contains(message)) return "message_excluded_after_run";
        if (restrictions.Count == 0) return null;

        var entities = new HashSet<Guid>();
        switch (table)
        {
            case "memory_participants" or "memory_entity_aliases": if (G("EntityId") is { } e1) entities.Add(e1); break;
            case "memory_entities": if (G("Id") is { } e2) entities.Add(e2); break;
            case "memory_relations":
                if (G("SubjectEntityId") is { } s) entities.Add(s);
                if (G("ObjectEntityId") is { } o) entities.Add(o);
                break;
            case "memory_records":
                if (G("AttributedEntityId") is { } a) entities.Add(a);
                var id = G("Id")!.Value;
                if (ledgerParticipants.TryGetValue(id, out var fromLedger)) entities.UnionWith(fromLedger);
                entities.UnionWith((await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == id && p.EntityId != null)
                    .Select(p => p.EntityId!.Value).ToListAsync(ct)));
                break;
        }
        if (entities.Count == 0) return null;
        var group = await store.ResolveEntityGroupAsync(entities.ToList(), ct);
        foreach (var restriction in restrictions.Where(r => r.EntityIds.All(group.Contains)))
        {
            if (restriction.Kind == MemoryRestrictionKind.DoNotLearn || table != "memory_records") return "restricted_after_run";
            // A forget limit only covers what was told before it: a claim restated since is not what was forgotten.
            var claim = G("Id")!.Value;
            var times = new List<DateTimeOffset>(ledgerEvidence.GetValueOrDefault(claim) ?? []);
            times.AddRange(await db.MemoryEvidences.AsNoTracking().Where(x => x.MemoryId == claim).Select(x => x.ObservedAt).ToListAsync(ct));
            if (times.Count == 0 || times.Max() < restriction.LimitAt) return "restricted_after_run";
        }
        return null;
    }
}
