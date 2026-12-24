// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

// Loads everything in one read-only transaction, then prints counts and ids. Texts leave only with show.
public static class AdminCheck
{
    public static async Task<object> RunAsync(AegisDbContext db, bool show, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct); // one snapshot for every query
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var data = await LoadAsync(db, ct);
        await transaction.RollbackAsync(ct);

        var findings = MemoryCheck.Run(data, clock.GetUtcNow());
        var texts = data.Records.ToDictionary(r => r.Id, r => r.Content);
        return new
        {
            mode = "check",
            counts = MemoryCheck.Kinds.ToDictionary(k => k, k => findings.Count(f => f.Kind == k)),
            findings = findings.Select(f => show
                ? (object)new { kind = f.Kind, claimId = f.ClaimId, related = f.Related, text = texts.GetValueOrDefault(f.ClaimId) }
                : new { kind = f.Kind, claimId = f.ClaimId, related = f.Related }),
        };
    }

    private static async Task<MemoryCheckData> LoadAsync(AegisDbContext db, CancellationToken ct)
    {
        var records = await db.MemoryRecords.AsNoTracking().ToListAsync(ct);
        var participants = await db.MemoryParticipants.AsNoTracking().ToListAsync(ct);
        var entities = await db.MemoryEntities.AsNoTracking().ToListAsync(ct);
        var names = await new MemoryStore(db).ListEntityNamesAsync(ct);
        var relations = await db.MemoryRelations.AsNoTracking().ToListAsync(ct);
        var relationEvidence = await db.MemoryRelationEvidences.AsNoTracking().ToListAsync(ct);
        var links = await db.MemoryClaimLinks.AsNoTracking().ToListAsync(ct);
        var evidence = await db.MemoryEvidences.AsNoTracking().ToListAsync(ct);
        var supportIds = participants.Where(p => p.SupportMessageId is not null).Select(p => p.SupportMessageId!.Value).Distinct().ToArray();
        var messages = await db.ChatMessages.AsNoTracking().Where(m => supportIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Content, ct);
        return new(records, participants, entities, names, relations, relationEvidence, links, evidence, messages);
    }
}
