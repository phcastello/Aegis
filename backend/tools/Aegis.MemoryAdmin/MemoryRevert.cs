// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aegis.MemoryAdmin;

public sealed record KeptRow(string Table, string Key, string Reason);

public sealed record RevertResult(bool Committed, int Removed, int Restored, int Changed, int Absent,
    IReadOnlyList<KeptRow> Kept, IReadOnlyList<LedgerEntry> Entries, string? Xid, IReadOnlyDictionary<string, string> Fingerprint);

// Undoes one confirmed run by walking its ledgers backwards. A row that later work changed, referenced or forgot is kept
// and listed with the reason: revert never destroys later work or brings back what the owner asked to forget.
public static class MemoryRevert
{
    public static async Task<RevertResult> RunAsync(AegisDbContext db, string stateDir, string targetRun, string revertRun,
        bool dryRun, TimeProvider clock, Func<MemorySnapshot, string?>? gate, CancellationToken ct)
    {
        var checks = await LedgerRecovery.ClassifyAsync(db, stateDir, writeMissingDone: true, ct);
        var target = checks.Where(c => c.Run == targetRun).ToList();
        if (target.Count == 0) throw new InvalidOperationException("Execução sem ledger: " + targetRun);
        if (target.Any(c => c.State == LedgerState.Reverted)) throw new InvalidOperationException("Execução já desfeita.");
        if (target.Any(c => c.State != LedgerState.Confirmed))
            throw new InvalidOperationException("Execução não confirmada: " + string.Join("; ", target.Where(c => c.State != LedgerState.Confirmed).Select(c => c.Reason)));

        // Later ledgers first: the reverse of the order in which the run wrote.
        var entries = target.OrderByDescending(c => c.Sequence)
            .SelectMany(c => LedgerStore.Entries(LedgerStore.Read(LedgerStore.LedgerPath(stateDir, targetRun, c.Sequence)))).ToList();

        var kept = new List<KeptRow>();
        var counts = new int[4]; // removed, restored, changed, absent
        var queued = new HashSet<string>(StringComparer.Ordinal);
        var result = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, revertRun, 1, "revert", targetRun, dryRun), async before =>
        {
            if (gate?.Invoke(before) is { } refusal) throw new AdminRefusedException(refusal);
            var connection = db.Database.GetDbConnection();
            var transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            var sql = new AdminSql(connection, transaction, before, await AdminSql.LoadForeignKeysAsync(connection, transaction, ct));
            var depth = Depths(sql.ForeignKeys);
            // Children leave before parents; parents come back before children; updates last.
            foreach (var e in entries.Where(e => e.Op == LedgerOp.Inserted).OrderByDescending(e => depth(e.Table)).ThenBy(e => e.Key, StringComparer.Ordinal))
                await UndoInsertAsync(db, sql, e, clock, queued, kept, counts, ct);
            foreach (var e in entries.Where(e => e.Op == LedgerOp.Deleted).OrderBy(e => depth(e.Table)).ThenBy(e => e.Key, StringComparer.Ordinal))
                await RestoreAsync(db, sql, e, clock, queued, kept, counts, ct);
            foreach (var e in entries.Where(e => e.Op == LedgerOp.Updated).OrderBy(e => depth(e.Table)).ThenBy(e => e.Key, StringComparer.Ordinal))
                await UndoUpdateAsync(db, sql, e, clock, queued, kept, counts, ct);
        }, ct);
        return new RevertResult(result.Committed, counts[0], counts[1], counts[2], counts[3], kept, result.Entries, result.Xid, result.Fingerprint);
    }

    private static async Task UndoInsertAsync(AegisDbContext db, AdminSql sql, LedgerEntry e, TimeProvider clock,
        HashSet<string> queued, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var now = await sql.CurrentRowAsync(e.Table, e.Key, ct);
        if (now is null) { counts[3]++; return; }
        if (now != e.After) { kept.Add(new KeptRow(e.Table, e.Key, "changed_after_run")); return; }
        foreach (var fk in sql.ForeignKeys.Where(f => f.ParentTable == e.Table))
        {
            var value = AdminSql.ValueOf(now, fk.ParentColumn);
            if (value is not null && await sql.ExistsAsync(fk.ChildTable, fk.ChildColumn, value, ct))
            {
                kept.Add(new KeptRow(e.Table, e.Key, "referenced_by_later_work:" + fk.ChildTable));
                return;
            }
        }
        var values = new List<string>();
        var where = sql.Predicate(e.Table, e.Key, "x", values);
        await sql.ExecuteAsync($"DELETE FROM {MemorySnapshotReader.Ident(e.Table)} AS x WHERE {where}", values, ct);
        counts[0]++;
        await EnqueueFor(db, sql, e.Table, now, MemoryProjectionOperation.Delete, clock, queued, ct);
    }

    private static async Task RestoreAsync(AegisDbContext db, AdminSql sql, LedgerEntry e, TimeProvider clock,
        HashSet<string> queued, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var before = e.Before!;
        if (await sql.CurrentRowAsync(e.Table, e.Key, ct) is not null) { kept.Add(new KeptRow(e.Table, e.Key, "exists_now")); return; }
        var reason = await ReferenceProblemAsync(sql, e.Table, before, ct);
        if (reason is not null) { kept.Add(new KeptRow(e.Table, e.Key, reason)); return; }
        var values = new List<string> { before };
        await sql.ExecuteAsync($"INSERT INTO {MemorySnapshotReader.Ident(e.Table)} SELECT (jsonb_populate_record(NULL::{MemorySnapshotReader.Ident(e.Table)}, " +
            "CAST(@p0 AS jsonb))).*", values, ct);
        counts[1]++;
        await EnqueueFor(db, sql, e.Table, before, MemoryProjectionOperation.Upsert, clock, queued, ct);
    }

    private static async Task UndoUpdateAsync(AegisDbContext db, AdminSql sql, LedgerEntry e, TimeProvider clock,
        HashSet<string> queued, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var now = await sql.CurrentRowAsync(e.Table, e.Key, ct);
        if (now is null) { kept.Add(new KeptRow(e.Table, e.Key, "missing_now")); return; }
        if (now != e.After) { kept.Add(new KeptRow(e.Table, e.Key, "changed_after_run")); return; }
        var reason = await ReferenceProblemAsync(sql, e.Table, e.Before!, ct);
        if (reason is not null) { kept.Add(new KeptRow(e.Table, e.Key, reason)); return; }
        var columns = JsonDocument.Parse(e.Before!).RootElement.EnumerateObject().Select(p => MemorySnapshotReader.Ident(p.Name)).ToList();
        var values = new List<string> { e.Before! };
        var where = sql.Predicate(e.Table, e.Key, "x", values);
        var table = MemorySnapshotReader.Ident(e.Table);
        await sql.ExecuteAsync($"UPDATE {table} AS x SET ({string.Join(",", columns)}) = (SELECT {string.Join(",", columns.Select(c => "r." + c))} " +
            $"FROM jsonb_populate_record(NULL::{table}, CAST(@p0 AS jsonb)) AS r) WHERE {where}", values, ct);
        counts[2]++;
        await EnqueueFor(db, sql, e.Table, e.Before!, MemoryProjectionOperation.Upsert, clock, queued, ct);
    }

    // Lineage forgotten after the run, or a referenced row that is gone or forgotten: the row is kept, not restored.
    private static async Task<string?> ReferenceProblemAsync(AdminSql sql, string table, string rowJson, CancellationToken ct)
    {
        if (table == "memory_records" && ValueOfRaw(rowJson, "LineageId") is { } lineage)
        {
            var values = new List<string> { lineage };
            var forgotten = await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records x WHERE to_jsonb(x) -> 'LineageId' = CAST(@p0 AS jsonb) " +
                "AND to_jsonb(x) ->> 'ForgottenAt' IS NOT NULL)", values, ct);
            if (forgotten == "True") return "lineage_forgotten";
        }
        foreach (var fk in sql.ForeignKeys.Where(f => f.ChildTable == table))
        {
            var value = AdminSql.ValueOf(rowJson, fk.ChildColumn);
            if (value is null) continue;
            if (!await sql.ExistsAsync(fk.ParentTable, fk.ParentColumn, value, ct)) return "reference_missing:" + fk.ChildColumn;
            if (fk.ParentTable == "memory_records" && await ForgottenRecordAsync(sql, value, ct)) return "claim_forgotten";
        }
        return null;
    }

    private static async Task<bool> ForgottenRecordAsync(AdminSql sql, string jsonId, CancellationToken ct)
    {
        var values = new List<string> { jsonId };
        return await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records x WHERE to_jsonb(x) -> 'Id' = CAST(@p0 AS jsonb) " +
            "AND to_jsonb(x) ->> 'ForgottenAt' IS NOT NULL)", values, ct) == "True";
    }

    private static string? ValueOfRaw(string rowJson, string column)
    {
        using var document = JsonDocument.Parse(rowJson);
        return document.RootElement.TryGetProperty(column, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : null;
    }

    private static async Task EnqueueFor(AegisDbContext db, AdminSql sql, string table, string rowJson, MemoryProjectionOperation operation,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        if (table is not ("memory_records" or "memory_entities" or "memory_relations")) return;
        using var document = JsonDocument.Parse(rowJson);
        var id = Guid.Parse(document.RootElement.GetProperty("Id").GetString()!);
        var revision = document.RootElement.GetProperty("Revision").GetInt32();
        await sql.EnqueueAsync(db, clock, table, id, revision, operation, queued, ct);
    }

    // Depth along foreign keys: 0 for a table that references nothing in memory. Children get a larger depth than their parents.
    private static Func<string, int> Depths(IReadOnlyList<ForeignKey> keys)
    {
        var memo = new Dictionary<string, int>(StringComparer.Ordinal);
        int Depth(string table, HashSet<string> visiting)
        {
            if (memo.TryGetValue(table, out var known)) return known;
            if (!visiting.Add(table)) return 0; // self reference: ignored for ordering, checked for existence
            var value = keys.Where(k => k.ChildTable == table && k.ParentTable != table)
                .Select(k => 1 + Depth(k.ParentTable, visiting)).DefaultIfEmpty(0).Max();
            visiting.Remove(table);
            memo[table] = value;
            return value;
        }
        return table => Depth(table, new HashSet<string>(StringComparer.Ordinal));
    }
}
