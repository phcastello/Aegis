// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

public static partial class MemoryEdit
{
    // Physical merge: everything that pointed to the source points to the target, then the source row goes.
    // Maintenance is not forgetting, so no restriction is created; the restrictions that named the source now name the target.
    private static async Task<string> MergeEntityAsync(AegisDbContext db, AdminSql sql, JsonElement op, Dictionary<string, Guid> keys,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var source = await ResolveAsync(sql, "memory_entities", Required(op, "id"), keys, ct);
        var target = await ResolveAsync(sql, "memory_entities", Required(op, "into"), keys, ct);
        if (source == target) throw new AdminRefusedException("merge-entity: an entity cannot be merged into itself");
        var from = await db.MemoryEntities.AsNoTracking().FirstAsync(e => e.Id == source, ct);
        var into = await db.MemoryEntities.AsNoTracking().FirstAsync(e => e.Id == target, ct);
        if (from.IsOwner) throw new AdminRefusedException("merge-entity: the owner cannot be merged into another entity");
        if (into.RetiredAt is not null) throw new AdminRefusedException("merge-entity: the target is retired");
        if (into.MergedIntoId is not null) throw new AdminRefusedException("merge-entity: the target is already merged into another entity");
        // The target is not merged, so no chain can lead back to the source; this also catches a target that others merged into the source.
        for (var cursor = into.MergedIntoId; cursor is not null;)
        {
            if (cursor == source) throw new AdminRefusedException("merge-entity: this merge would create a cycle");
            cursor = await db.MemoryEntities.AsNoTracking().Where(e => e.Id == cursor).Select(e => e.MergedIntoId).FirstOrDefaultAsync(ct);
        }
        bool aliasName = op.TryGetProperty("aliasName", out var flag) && flag.ValueKind == JsonValueKind.True;
        string s = source.ToString(), t = target.ToString(), stamp = Ts(now);

        // Their identity hash names the entity, so it is recomputed once everything points to the target.
        var affected = await sql.ColumnTextAsync("SELECT \"ClaimId\"::text FROM memory_participants WHERE \"EntityId\" = CAST(@p0 AS uuid) " +
            "UNION SELECT \"Id\"::text FROM memory_records WHERE \"AttributedEntityId\" = CAST(@p0 AS uuid)", [s], ct);

        await sql.ExecuteAsync("DELETE FROM memory_participants p WHERE p.\"EntityId\" = CAST(@p0 AS uuid) AND EXISTS (SELECT 1 FROM memory_participants q " +
            "WHERE q.\"ClaimId\" = p.\"ClaimId\" AND q.\"Role\" = p.\"Role\" AND q.\"EntityId\" = CAST(@p1 AS uuid))", [s, t], ct);
        await sql.ExecuteAsync("UPDATE memory_participants SET \"EntityId\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) " +
            "WHERE \"EntityId\" = CAST(@p0 AS uuid)", [s, t, stamp], ct);
        await sql.ExecuteAsync("UPDATE memory_records SET \"AttributedEntityId\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) " +
            "WHERE \"AttributedEntityId\" = CAST(@p0 AS uuid)", [s, t, stamp], ct);
        await sql.ExecuteAsync("UPDATE memory_restrictions SET \"EntityIds\" = (SELECT array_agg(DISTINCT x ORDER BY x) FROM unnest(array_replace(\"EntityIds\", " +
            "CAST(@p0 AS uuid), CAST(@p1 AS uuid))) AS x), \"UpdatedAt\" = CAST(@p2 AS timestamptz) WHERE CAST(@p0 AS uuid) = ANY(\"EntityIds\")", [s, t, stamp], ct);

        await sql.ExecuteAsync("DELETE FROM memory_entity_aliases a WHERE a.\"EntityId\" = CAST(@p0 AS uuid) AND EXISTS (SELECT 1 FROM memory_entity_aliases o " +
            "WHERE o.\"EntityId\" = CAST(@p1 AS uuid) AND o.\"NormalizedAlias\" = a.\"NormalizedAlias\")", [s, t], ct);
        var aliasesMoved = await sql.ExecuteAsync("UPDATE memory_entity_aliases SET \"EntityId\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) " +
            "WHERE \"EntityId\" = CAST(@p0 AS uuid)", [s, t, stamp], ct);
        if (aliasName && from.NormalizedName != into.NormalizedName && await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_entity_aliases " +
            "WHERE \"EntityId\" = CAST(@p0 AS uuid) AND \"NormalizedAlias\" = @p1)", [t, from.NormalizedName], ct) != "True")
        {
            db.MemoryEntityAliases.Add(new MemoryEntityAlias(target, from.CanonicalName, now));
            await db.SaveChangesAsync(ct);
            aliasesMoved++;
        }
        await sql.ExecuteAsync("UPDATE memory_entities SET \"MergedIntoId\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) " +
            "WHERE \"MergedIntoId\" = CAST(@p0 AS uuid)", [s, t, stamp], ct);

        var dropped = await MoveRelationsAsync(db, sql, source, target, clock, queued, ct);

        // Safety net: anything that still points to the source would be left dangling by the delete.
        var idJson = JsonSerializer.Serialize(s);
        foreach (var fk in sql.ForeignKeys.Where(f => f.ParentTable == "memory_entities"))
            if (await sql.ExistsAsync(fk.ChildTable, fk.ChildColumn, idJson, ct))
                throw new AdminRefusedException($"merge-entity: still referenced by {fk.ChildTable}.{fk.ChildColumn}");
        await sql.ExecuteAsync("DELETE FROM memory_entities WHERE \"Id\" = CAST(@p0 AS uuid)", [s], ct);
        await sql.EnqueueAsync(db, clock, "memory_entities", source, from.Revision, MemoryProjectionOperation.Delete, queued, ct);
        if (aliasesMoved > 0) await BumpEntityRevisionAsync(db, sql, target, now, clock, queued, ct);
        await db.SaveChangesAsync(ct);
        await RehashAsync(db, sql, affected, ct);
        return $"{s} -> {t}" + (dropped.Count == 0 ? "" : " dropped_self_relations=" + string.Join(",", dropped));
    }

    // Recreates every relation of the source, of any status, on the target with the same evidence and dates.
    private static async Task<List<Guid>> MoveRelationsAsync(AegisDbContext db, AdminSql sql, Guid source, Guid target, TimeProvider clock,
        HashSet<string> queued, CancellationToken ct)
    {
        var relations = await db.MemoryRelations.AsNoTracking().Where(r => r.SubjectEntityId == source || r.ObjectEntityId == source)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        var map = new Dictionary<Guid, Guid?>();
        var dropped = new List<Guid>();
        foreach (var relation in relations)
        {
            var subject = relation.SubjectEntityId == source ? target : relation.SubjectEntityId;
            var @object = relation.ObjectEntityId == source ? target : relation.ObjectEntityId;
            var id = relation.Id.ToString();
            if (subject == @object)
            {
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_relations WHERE \"SupersededById\" = CAST(@p0 AS uuid) AND \"Id\" <> CAST(@p0 AS uuid))", [id], ct) == "True")
                    throw new AdminRefusedException("merge-entity: a relation that would link the entity to itself replaces another relation");
                map[relation.Id] = null;
                dropped.Add(relation.Id);
                continue;
            }
            string? reused = null;
            if (relation.Status == MemoryStatus.Active)
                reused = await sql.ScalarTextAsync("SELECT \"Id\"::text FROM memory_relations WHERE \"SubjectEntityId\" = CAST(@p0 AS uuid) AND \"Predicate\" = @p1 " +
                    "AND \"ObjectEntityId\" = CAST(@p2 AS uuid) AND \"Status\" = 'Active' LIMIT 1", [subject.ToString(), relation.Predicate, @object.ToString()], ct);
            var created = reused ?? Guid.NewGuid().ToString();
            if (reused is null)
            {
                await sql.ExecuteAsync("INSERT INTO memory_relations (\"Id\", \"CreatedAt\", \"UpdatedAt\", \"SubjectEntityId\", \"Predicate\", \"ObjectEntityId\", \"Status\", " +
                    "\"ValidFrom\", \"ValidUntil\", \"SupersededAt\", \"SupersededById\", \"ForgottenAt\", \"Revision\") SELECT CAST(@p0 AS uuid), \"CreatedAt\", \"UpdatedAt\", " +
                    "CAST(@p1 AS uuid), \"Predicate\", CAST(@p2 AS uuid), \"Status\", \"ValidFrom\", \"ValidUntil\", \"SupersededAt\", \"SupersededById\", \"ForgottenAt\", \"Revision\" " +
                    "FROM memory_relations WHERE \"Id\" = CAST(@p3 AS uuid)", [created, subject.ToString(), @object.ToString(), id], ct);
                await sql.EnqueueAsync(db, clock, "memory_relations", Guid.Parse(created), relation.Revision,
                    relation.Status == MemoryStatus.Active ? MemoryProjectionOperation.Upsert : MemoryProjectionOperation.Delete, queued, ct);
            }
            await sql.ExecuteAsync("INSERT INTO memory_relation_evidence (\"RelationId\", \"MemoryId\", \"CreatedAt\") SELECT CAST(@p0 AS uuid), \"MemoryId\", \"CreatedAt\" " +
                "FROM memory_relation_evidence WHERE \"RelationId\" = CAST(@p1 AS uuid) ON CONFLICT DO NOTHING", [created, id], ct);
            map[relation.Id] = Guid.Parse(created);
        }
        // A relation that replaced another one is now replaced by its copy.
        foreach (var (old, copy) in map.Where(m => m.Value is not null))
            await sql.ExecuteAsync("UPDATE memory_relations SET \"SupersededById\" = CAST(@p1 AS uuid) WHERE \"SupersededById\" = CAST(@p0 AS uuid) AND \"Id\" <> CAST(@p0 AS uuid)",
                [old.ToString(), copy!.Value.ToString()], ct);
        foreach (var relation in relations)
        {
            var id = relation.Id.ToString();
            await sql.ExecuteAsync("DELETE FROM memory_relation_evidence WHERE \"RelationId\" = CAST(@p0 AS uuid)", [id], ct);
        }
        // Old rows go in an order the supersession pointers allow: the ones nobody points to first.
        var pending = relations.Select(r => r.Id).ToList();
        while (pending.Count > 0)
        {
            var free = new List<Guid>();
            foreach (var id in pending)
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_relations WHERE \"SupersededById\" = CAST(@p0 AS uuid))", [id.ToString()], ct) != "True") free.Add(id);
            if (free.Count == 0) throw new AdminRefusedException("merge-entity: relations replace each other in a loop");
            foreach (var id in free)
            {
                var revision = relations.First(r => r.Id == id).Revision;
                await sql.ExecuteAsync("DELETE FROM memory_relations WHERE \"Id\" = CAST(@p0 AS uuid)", [id.ToString()], ct);
                await sql.EnqueueAsync(db, clock, "memory_relations", id, revision, MemoryProjectionOperation.Delete, queued, ct);
            }
            pending.RemoveAll(free.Contains);
        }
        return dropped;
    }
}
