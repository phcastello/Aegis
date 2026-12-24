// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Memory;

public sealed record MemoryLegacyLinkResult(int Records, int Participants, int Owners);

// Attaches active records written before claims to known entities, as participants only. Text, dates, status,
// evidence and validity never change, and no basis or certainty is invented. Repeating the run adds nothing new.
public sealed class MemoryLegacyLinker(AegisDbContext db, TimeProvider clock)
{
    private static readonly Regex Separators = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);

    public async Task<MemoryLegacyLinkResult> RunAsync(string ownerName, int batchSize, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var entities = (await db.MemoryEntities.AsNoTracking().Where(e => e.MergedIntoId == null && e.RetiredAt == null).ToArrayAsync(ct))
            .ToDictionary(e => e.Id);
        var aliases = await db.MemoryEntityAliases.AsNoTracking().ToArrayAsync(ct);
        // Folded name -> entities carrying it, and the first spelling seen (kept as the mention of a pending participant).
        var names = new Dictionary<string, HashSet<Guid>>();
        var spelling = new Dictionary<string, string>();
        void Add(Guid entityId, string name)
        {
            var key = Fold(name);
            if (key.Length == 0) return;
            if (!names.TryGetValue(key, out var ids)) names[key] = ids = [];
            ids.Add(entityId);
            spelling.TryAdd(key, name);
        }
        foreach (var e in entities.Values) Add(e.Id, e.CanonicalName);
        foreach (var a in aliases) if (entities.ContainsKey(a.EntityId)) Add(a.EntityId, a.Alias);

        var owners = 0;
        var ownerKey = Fold(ownerName);
        if (ownerKey.Length > 0 && names.TryGetValue(ownerKey, out var ownerIds) && ownerIds.Count == 1 &&
            !await db.MemoryEntities.AnyAsync(e => e.IsOwner && e.MergedIntoId == null, ct))
        {
            var owner = await db.MemoryEntities.FirstAsync(e => e.Id == ownerIds.Single(), ct);
            owner.MarkOwner(now);
            await db.SaveChangesAsync(ct);
            owners = 1;
        }

        // A record someone already resolved (who is in it was decided) is never guessed at again.
        var ids = await db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active && r.Basis == null
                && !db.MemoryParticipants.Any(p => p.ClaimId == r.Id && p.Link == MemoryParticipantLink.Resolved))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).ToArrayAsync(ct);
        var records = 0;
        var participants = 0;
        foreach (var batch in ids.Chunk(batchSize))
        {
            ct.ThrowIfCancellationRequested();
            var rows = await db.MemoryRecords.AsNoTracking().Where(r => batch.Contains(r.Id) && r.Status == MemoryStatus.Active && r.Basis == null).ToArrayAsync(ct);
            var have = (await db.MemoryParticipants.AsNoTracking().Where(p => batch.Contains(p.ClaimId))
                .Select(p => new { p.ClaimId, p.EntityId, p.NormalizedMention }).ToArrayAsync(ct))
                .Select(p => Key(p.ClaimId, p.EntityId, p.EntityId == null ? p.NormalizedMention : null)).ToHashSet();
            var support = await (from e in db.MemoryRelationEvidences.AsNoTracking()
                                 join r in db.MemoryRelations.AsNoTracking() on e.RelationId equals r.Id
                                 where batch.Contains(e.MemoryId) && r.Status == MemoryStatus.Active
                                 select new { e.MemoryId, r.SubjectEntityId, r.ObjectEntityId }).ToArrayAsync(ct);

            foreach (var row in rows)
            {
                records++;
                var text = " " + Fold(row.Content) + " ";
                var linked = new HashSet<Guid>();
                foreach (var s in support.Where(x => x.MemoryId == row.Id))
                    foreach (var id in new[] { s.SubjectEntityId, s.ObjectEntityId })
                        if (entities.ContainsKey(id)) linked.Add(id);
                var shared = new List<string>();
                foreach (var (key, ids2) in names)
                {
                    if (!text.Contains(" " + key + " ", StringComparison.Ordinal)) continue;
                    if (ids2.Count == 1) linked.Add(ids2.Single());
                    else shared.Add(spelling[key]);   // never Resolved: the name fits more than one entity
                }
                foreach (var entityId in linked)
                    if (have.Add(Key(row.Id, entityId, null)))
                    {
                        db.MemoryParticipants.Add(new MemoryParticipant(row.Id, entityId, "mencionado", null, null, null,
                            MemoryParticipantLink.Probable, now));
                        participants++;
                    }
                foreach (var name in shared.Distinct())
                    if (have.Add(Key(row.Id, null, MemoryText.Normalize(name, 200))))
                    {
                        db.MemoryParticipants.Add(new MemoryParticipant(row.Id, null, "mencionado", name, null, null, MemoryParticipantLink.Pending, now));
                        participants++;
                    }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return new(records, participants, owners);
    }

    private static string Key(Guid claimId, Guid? entityId, string? mention) => $"{claimId}|{entityId}|{mention}";

    // Accents and case do not count, and punctuation separates words, so matches are whole words only.
    private static string Fold(string value)
    {
        var plain = new string(value.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return string.Join(' ', Separators.Split(plain.ToUpperInvariant()).Where(x => x.Length > 0));
    }
}
