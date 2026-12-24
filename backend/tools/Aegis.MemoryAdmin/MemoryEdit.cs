// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aegis.MemoryAdmin;

// A refused plan or revert is rolled back as a whole: nothing of it stays.
public sealed class AdminRefusedException(string message) : Exception(message);

public static partial class MemoryEdit
{
    private static readonly HashSet<string> Implemented = ["create-entity", "add-alias", "rename-entity", "retype-entity",
        "delete-claim", "delete-relation", "delete-entity", "merge-claim", "rewrite-claim", "link-claim", "create-claim", "merge-entity"];

    [GeneratedRegex("^[0-9a-fA-F-]{8,36}$")]
    private static partial Regex IdPrefix();

    // Validates shape and names before any database access. Omitted fields are not defaulted here.
    public static IReadOnlyList<JsonElement> ParseOps(byte[] plan)
    {
        using var document = JsonDocument.Parse(plan);
        if (!document.RootElement.TryGetProperty("ops", out var ops) || ops.ValueKind != JsonValueKind.Array || ops.GetArrayLength() == 0)
            throw new InvalidDataException("Plano sem operações.");
        var result = new List<JsonElement>();
        foreach (var op in ops.EnumerateArray())
        {
            var name = op.TryGetProperty("op", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
            if (!Implemented.Contains(name)) throw new AdminRefusedException($"unknown operation: '{name}'");
            if (!op.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(reason.GetString()))
                throw new AdminRefusedException($"{name}: 'reason' is required");
            // JsonElement stays valid only while the document lives, so keep a clone.
            result.Add(op.Clone());
        }
        return result;
    }

    // Runs the whole plan in one ledger transaction. Returns the ledger result and one line per operation.
    // gate runs first, inside the transaction, on the state it sees: a non-null reason refuses the whole plan.
    public static async Task<(LedgerTxResult Result, IReadOnlyList<string> Log)> RunAsync(AegisDbContext db, string stateDir, string run,
        IReadOnlyList<JsonElement> ops, bool dryRun, TimeProvider clock, Func<MemorySnapshot, string?>? gate, CancellationToken ct,
        LedgerFailPoint failAt = LedgerFailPoint.None)
    {
        var log = new List<string>();
        var result = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, run, 1, "edit", null, dryRun, failAt), async before =>
        {
            if (gate?.Invoke(before) is { } refusal) throw new AdminRefusedException(refusal);
            var connection = db.Database.GetDbConnection();
            var transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            var sql = new AdminSql(connection, transaction, before, await AdminSql.LoadForeignKeysAsync(connection, transaction, ct));
            var keys = new Dictionary<string, Guid>(StringComparer.Ordinal);
            var queued = new HashSet<string>(StringComparer.Ordinal);
            foreach (var op in ops)
            {
                var name = op.GetProperty("op").GetString()!;
                var line = await ApplyAsync(db, sql, op, name, keys, clock, queued, ct);
                log.Add(name + " " + line);
                // Later raw SQL in this plan must see the rows that EF just added.
                await db.SaveChangesAsync(ct);
                // Raw SQL changed rows behind EF: the next operation reads them fresh.
                db.ChangeTracker.Clear();
            }
        }, ct);
        return (result, log);
    }

    private static async Task<string> ApplyAsync(AegisDbContext db, AdminSql sql, JsonElement op, string name, Dictionary<string, Guid> keys,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        switch (name)
        {
            case "create-entity":
            {
                var entity = new MemoryEntity(Required(op, "name"), Optional(op, "type"), now);
                db.MemoryEntities.Add(entity);
                await db.SaveChangesAsync(ct);
                if (Optional(op, "key") is { } key) keys[key] = entity.Id;
                if (op.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array)
                    foreach (var alias in aliases.EnumerateArray())
                        db.MemoryEntityAliases.Add(new MemoryEntityAlias(entity.Id, alias.GetString() ?? "", now));
                await db.SaveChangesAsync(ct);
                await sql.EnqueueAsync(db, clock, "memory_entities", entity.Id, 1, MemoryProjectionOperation.Upsert, queued, ct);
                return entity.Id.ToString();
            }
            case "add-alias":
            {
                var entity = await ResolveAsync(sql, "memory_entities", Required(op, "entity"), keys, ct);
                var alias = new MemoryEntityAlias(entity, Required(op, "alias"), now);
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_entity_aliases WHERE \"EntityId\" = CAST(@p0 AS uuid) " +
                    "AND \"NormalizedAlias\" = @p1)", [entity.ToString(), alias.NormalizedAlias], ct) == "True")
                    throw new AdminRefusedException("alias already exists for the entity");
                db.MemoryEntityAliases.Add(alias);
                await db.SaveChangesAsync(ct);
                await BumpEntityRevisionAsync(db, sql, entity, now, clock, queued, ct);
                return entity.ToString();
            }
            case "rename-entity":
            {
                var entity = await ResolveAsync(sql, "memory_entities", Required(op, "id"), keys, ct);
                var name2 = Required(op, "name");
                await sql.ExecuteAsync("UPDATE memory_entities SET \"CanonicalName\" = @p0, \"NormalizedName\" = @p1, " +
                    "\"Revision\" = \"Revision\" + 1, \"UpdatedAt\" = CAST(@p2 AS timestamptz) WHERE \"Id\" = CAST(@p3 AS uuid)",
                    [MemoryText.Clean(name2, 200), MemoryText.Normalize(name2, 200), now.ToString("O", CultureInfo.InvariantCulture), entity.ToString()], ct);
                await BumpEnqueueAsync(db, sql, entity, clock, queued, ct);
                return entity.ToString();
            }
            case "retype-entity":
            {
                var entity = await ResolveAsync(sql, "memory_entities", Required(op, "id"), keys, ct);
                await sql.ExecuteAsync("UPDATE memory_entities SET \"EntityType\" = @p0, \"Revision\" = \"Revision\" + 1, " +
                    "\"UpdatedAt\" = CAST(@p1 AS timestamptz) WHERE \"Id\" = CAST(@p2 AS uuid)",
                    [MemoryText.Normalize(Required(op, "type"), 40), now.ToString("O", CultureInfo.InvariantCulture), entity.ToString()], ct);
                await BumpEnqueueAsync(db, sql, entity, clock, queued, ct);
                return entity.ToString();
            }
            case "delete-claim":
            {
                var claim = await ResolveAsync(sql, "memory_records", Required(op, "id"), keys, ct);
                var idText = claim.ToString();
                var status = await sql.ScalarTextAsync("SELECT \"Status\" FROM memory_records WHERE \"Id\" = CAST(@p0 AS uuid)", [idText], ct);
                if (status != "Active") throw new AdminRefusedException("delete-claim: only an Active claim can be deleted");
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records WHERE \"SupersededById\" = CAST(@p0 AS uuid))", [idText], ct) == "True")
                    throw new AdminRefusedException("delete-claim: another record was superseded by this claim");
                var revision = int.Parse(await sql.ScalarTextAsync("SELECT \"Revision\" FROM memory_records WHERE \"Id\" = CAST(@p0 AS uuid)", [idText], ct) ?? "1", CultureInfo.InvariantCulture);
                var relations = await sql.ColumnTextAsync("SELECT DISTINCT \"RelationId\"::text FROM memory_relation_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)", [idText], ct);
                await sql.ExecuteAsync("DELETE FROM memory_relation_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)", [idText], ct);
                await sql.ExecuteAsync("DELETE FROM memory_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)", [idText], ct);
                await sql.ExecuteAsync("DELETE FROM memory_participants WHERE \"ClaimId\" = CAST(@p0 AS uuid)", [idText], ct);
                await sql.ExecuteAsync("DELETE FROM memory_claim_links WHERE \"SourceClaimId\" = CAST(@p0 AS uuid) OR \"TargetClaimId\" = CAST(@p0 AS uuid)", [idText], ct);
                await sql.ExecuteAsync("DELETE FROM memory_records WHERE \"Id\" = CAST(@p0 AS uuid)", [idText], ct);
                // Relations left without any evidence go too; each one gets its own delete job.
                foreach (var relation in relations)
                {
                    if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_relation_evidence WHERE \"RelationId\" = CAST(@p0 AS uuid))", [relation], ct) == "True") continue;
                    await DeleteRelationRowAsync(db, sql, relation, clock, queued, ct);
                }
                await sql.EnqueueAsync(db, clock, "memory_records", claim, revision, MemoryProjectionOperation.Delete, queued, ct);
                return idText;
            }
            case "delete-relation":
            {
                var relation = await ResolveAsync(sql, "memory_relations", Required(op, "id"), keys, ct);
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_relations WHERE \"SupersededById\" = CAST(@p0 AS uuid))", [relation.ToString()], ct) == "True")
                    throw new AdminRefusedException("delete-relation: another relation was superseded by this one");
                await sql.ExecuteAsync("DELETE FROM memory_relation_evidence WHERE \"RelationId\" = CAST(@p0 AS uuid)", [relation.ToString()], ct);
                await DeleteRelationRowAsync(db, sql, relation.ToString(), clock, queued, ct);
                return relation.ToString();
            }
            case "delete-entity":
            {
                var entity = await ResolveAsync(sql, "memory_entities", Required(op, "id"), keys, ct);
                var idJson = JsonSerializer.Serialize(entity.ToString());
                foreach (var fk in sql.ForeignKeys.Where(f => f.ParentTable == "memory_entities"))
                    if (await sql.ExistsAsync(fk.ChildTable, fk.ChildColumn, idJson, ct))
                        throw new AdminRefusedException($"delete-entity: still referenced by {fk.ChildTable}.{fk.ChildColumn}");
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records WHERE \"AttributedEntityId\" = CAST(@p0 AS uuid))", [entity.ToString()], ct) == "True")
                    throw new AdminRefusedException("delete-entity: still attributed by a claim");
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_restrictions WHERE CAST(@p0 AS uuid) = ANY(\"EntityIds\"))", [entity.ToString()], ct) == "True")
                    throw new AdminRefusedException("delete-entity: still named by a restriction");
                var revision = int.Parse(await sql.ScalarTextAsync("SELECT \"Revision\" FROM memory_entities WHERE \"Id\" = CAST(@p0 AS uuid)", [entity.ToString()], ct) ?? "1", CultureInfo.InvariantCulture);
                await sql.ExecuteAsync("DELETE FROM memory_entities WHERE \"Id\" = CAST(@p0 AS uuid)", [entity.ToString()], ct);
                await sql.EnqueueAsync(db, clock, "memory_entities", entity, revision, MemoryProjectionOperation.Delete, queued, ct);
                return entity.ToString();
            }
            case "merge-claim": return await MergeClaimAsync(db, sql, op, keys, clock, queued, ct);
            case "rewrite-claim": return await RewriteClaimAsync(db, sql, op, keys, clock, queued, ct);
            case "link-claim": return await LinkClaimAsync(db, sql, op, keys, clock, queued, ct);
            case "create-claim": return await CreateClaimAsync(db, sql, op, keys, clock, queued, ct);
            case "merge-entity": return await MergeEntityAsync(db, sql, op, keys, clock, queued, ct);
            default:
                throw new AdminRefusedException($"unknown operation: '{name}'");
        }
    }

    private static async Task DeleteRelationRowAsync(AegisDbContext db, AdminSql sql, string relationId, TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var revision = int.Parse(await sql.ScalarTextAsync("SELECT \"Revision\" FROM memory_relations WHERE \"Id\" = CAST(@p0 AS uuid)", [relationId], ct) ?? "1", CultureInfo.InvariantCulture);
        await sql.ExecuteAsync("DELETE FROM memory_relations WHERE \"Id\" = CAST(@p0 AS uuid)", [relationId], ct);
        await sql.EnqueueAsync(db, clock, "memory_relations", Guid.Parse(relationId), revision, MemoryProjectionOperation.Delete, queued, ct);
    }

    private static async Task BumpEntityRevisionAsync(AegisDbContext db, AdminSql sql, Guid entity, DateTimeOffset now, TimeProvider clock,
        HashSet<string> queued, CancellationToken ct)
    {
        await sql.ExecuteAsync("UPDATE memory_entities SET \"Revision\" = \"Revision\" + 1, \"UpdatedAt\" = CAST(@p0 AS timestamptz) WHERE \"Id\" = CAST(@p1 AS uuid)",
            [now.ToString("O", CultureInfo.InvariantCulture), entity.ToString()], ct);
        await BumpEnqueueAsync(db, sql, entity, clock, queued, ct);
    }

    // The entity's revision was just increased: its current revision gets an upsert job.
    private static async Task BumpEnqueueAsync(AegisDbContext db, AdminSql sql, Guid entity, TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var revision = int.Parse(await sql.ScalarTextAsync("SELECT \"Revision\" FROM memory_entities WHERE \"Id\" = CAST(@p0 AS uuid)", [entity.ToString()], ct) ?? "1", CultureInfo.InvariantCulture);
        await sql.EnqueueAsync(db, clock, "memory_entities", entity, revision, MemoryProjectionOperation.Upsert, queued, ct);
    }

    // "@key" refers to an entity created earlier in the same plan. Otherwise an id or a unique prefix of at least 8 characters.
    private static async Task<Guid> ResolveAsync(AdminSql sql, string table, string value, Dictionary<string, Guid> keys, CancellationToken ct)
    {
        if (value.StartsWith('@'))
        {
            var known = keys.TryGetValue(value[1..], out var created) ? created : throw new AdminRefusedException("unknown key: " + value);
            // A key made for a claim cannot stand for an entity, and the other way round.
            if (await sql.ScalarTextAsync($"SELECT EXISTS (SELECT 1 FROM {MemorySnapshotReader.Ident(table)} WHERE \"Id\" = CAST(@p0 AS uuid))", [known.ToString()], ct) != "True")
                throw new AdminRefusedException("key does not name a row of " + table + ": " + value);
            return known;
        }
        if (!IdPrefix().IsMatch(value)) throw new AdminRefusedException("invalid id: " + value);
        var matches = await sql.ColumnTextAsync($"SELECT \"Id\"::text FROM {MemorySnapshotReader.Ident(table)} WHERE \"Id\"::text LIKE @p0 LIMIT 2",
            [value.ToLowerInvariant() + "%"], ct);
        return matches.Count switch
        {
            1 => Guid.Parse(matches[0]),
            0 => throw new AdminRefusedException("id not found in " + table + ": " + value),
            _ => throw new AdminRefusedException("ambiguous id prefix: " + value),
        };
    }

    internal static string Required(JsonElement op, string name) =>
        op.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw new AdminRefusedException($"'{name}' is required");

    internal static string? Optional(JsonElement op, string name) =>
        op.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
