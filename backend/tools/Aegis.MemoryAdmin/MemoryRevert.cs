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
        // A run that stopped halfway leaves blocks that were never applied: there is nothing to undo in them.
        if (target.Any(c => c.State is not (LedgerState.Confirmed or LedgerState.Interrupted)) || target.All(c => c.State == LedgerState.Interrupted))
            throw new InvalidOperationException("Execução não confirmada: " + string.Join("; ", target.Where(c => c.State != LedgerState.Confirmed).Select(c => c.Reason)));
        target.RemoveAll(c => c.State == LedgerState.Interrupted);

        // Later ledgers first: the reverse of the order in which the run wrote.
        var entries = target.OrderByDescending(c => c.Sequence)
            .SelectMany(c => LedgerStore.Entries(LedgerStore.Read(LedgerStore.LedgerPath(stateDir, targetRun, c.Sequence))))
            // The queue is derived and the workers change it: it is rebuilt from the rows that come back or leave, never copied back.
            .Where(e => e.Table != MemoryFingerprint.ExcludedTable).ToList();

        var baseline = LedgerStore.Read(LedgerStore.LedgerPath(stateDir, targetRun, target.Min(c => c.Sequence))).Context;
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
            var guard = await RestrictionGuard.LoadAsync(db, entries, baseline, ct);
            // Parents come back before children, then the updates go back, and only then do inserted rows leave (children first),
            // so a row that pointed to an inserted one no longer does when it goes.
            var restores = entries.Where(e => e.Op == LedgerOp.Deleted).OrderBy(e => depth(e.Table)).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
            foreach (var e in SelfOrdered(restores, e => e.Before, sql.ForeignKeys, referrerFirst: false))
                await RestoreAsync(db, sql, guard, e, clock, queued, kept, counts, ct);
            var doomed = await DecideInsertsAsync(sql, entries, depth, kept, counts, ct);
            // A version made by the run shares its lineage with the one it replaced; the old one cannot be active again beside it.
            foreach (var row in doomed.Keys.Where(r => r.Table == "memory_records"))
            {
                var values = new List<string>();
                await sql.ExecuteAsync($"UPDATE memory_records AS x SET \"LineageId\" = \"Id\" WHERE {sql.Predicate(row.Table, row.Key, "x", values)}", values, ct);
            }
            // Versions that end superseded go back first, so the one that ends active finds its lineage free. The entries come later
            // ledger first, so the last image kept for a row is the one it had before the run.
            var endsActive = new Dictionary<RowRef, bool>();
            foreach (var e in entries.Where(e => e.Op == LedgerOp.Updated)) endsActive[new RowRef(e.Table, e.Key)] = IsActiveRecord(e.Table, e.Before!);
            foreach (var e in entries.Where(e => e.Op == LedgerOp.Updated).OrderBy(e => depth(e.Table)).ThenBy(e => endsActive[new RowRef(e.Table, e.Key)]).ThenBy(e => e.Key, StringComparer.Ordinal))
                await UndoUpdateAsync(db, sql, guard, e, clock, queued, kept, counts, ct);
            await DeleteInsertsAsync(db, sql, doomed, depth, clock, queued, kept, counts, ct);
        }, ct);
        return new RevertResult(result.Committed, counts[0], counts[1], counts[2], counts[3], kept, result.Entries, result.Xid, result.Fingerprint);
    }

    // Decides first, deletes after. A row stays when later work changed it or when something that stays points to it:
    // what a kept row needs is kept with it, so nothing is left without its parent. A row that only an update of this run
    // points to does not stay: that update is undone before the delete.
    private static async Task<Dictionary<RowRef, (LedgerEntry Entry, string Now)>> DecideInsertsAsync(AdminSql sql, IReadOnlyList<LedgerEntry> entries,
        Func<string, int> depth, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var undoable = new Dictionary<RowRef, string>();
        foreach (var e in entries.Where(e => e.Op == LedgerOp.Updated))
            if (await sql.CurrentRowAsync(e.Table, e.Key, ct) == e.After) undoable[new RowRef(e.Table, e.Key)] = e.Before!;
        var keptRows = new HashSet<RowRef>();
        var candidates = new Dictionary<RowRef, (LedgerEntry Entry, string Now)>();
        foreach (var e in entries.Where(e => e.Op == LedgerOp.Inserted).OrderBy(e => depth(e.Table)).ThenBy(e => e.Key, StringComparer.Ordinal))
        {
            var now = await sql.CurrentRowAsync(e.Table, e.Key, ct);
            if (now is null) { counts[3]++; continue; }
            if (now != e.After) { kept.Add(new KeptRow(e.Table, e.Key, "changed_after_run")); keptRows.Add(new RowRef(e.Table, e.Key)); continue; }
            candidates[new RowRef(e.Table, e.Key)] = (e, now);
        }
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (row, candidate) in candidates.ToList())
            {
                string? reason = null;
                foreach (var fk in sql.ForeignKeys.Where(f => f.ParentTable == row.Table))
                {
                    if (AdminSql.ValueOf(candidate.Now, fk.ParentColumn) is not { } value) continue;
                    foreach (var key in await sql.ReferrerKeysAsync(fk.ChildTable, fk.ChildColumn, value, ct))
                    {
                        var referrer = new RowRef(fk.ChildTable, key);
                        if (candidates.ContainsKey(referrer)) continue;
                        if (undoable.TryGetValue(referrer, out var before) && AdminSql.ValueOf(before, fk.ChildColumn) != value) continue;
                        reason = "referenced_by_later_work:" + fk.ChildTable;
                    }
                }
                if (reason is null) continue;
                kept.Add(new KeptRow(row.Table, row.Key, reason));
                keptRows.Add(row);
                candidates.Remove(row);
                changed = true;
            }
        }
        return candidates;
    }

    private static async Task DeleteInsertsAsync(AegisDbContext db, AdminSql sql, Dictionary<RowRef, (LedgerEntry Entry, string Now)> doomed, Func<string, int> depth,
        TimeProvider clock, HashSet<string> queued, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var ordered = doomed.Values.Select(c => c.Entry).OrderByDescending(e => depth(e.Table)).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        foreach (var e in SelfOrdered(ordered, e => doomed[new RowRef(e.Table, e.Key)].Now, sql.ForeignKeys, referrerFirst: true))
        {
            var now = doomed[new RowRef(e.Table, e.Key)].Now;
            // An update that stayed (or a row that was kept just now) may still point here: the row stays too.
            string? reason = null;
            foreach (var fk in sql.ForeignKeys.Where(f => f.ParentTable == e.Table))
                if (AdminSql.ValueOf(now, fk.ParentColumn) is { } value && await sql.ExistsAsync(fk.ChildTable, fk.ChildColumn, value, ct))
                    reason = "referenced_by_later_work:" + fk.ChildTable;
            if (reason is not null) { kept.Add(new KeptRow(e.Table, e.Key, reason)); continue; }
            var values = new List<string>();
            var where = sql.Predicate(e.Table, e.Key, "x", values);
            await sql.ExecuteAsync($"DELETE FROM {MemorySnapshotReader.Ident(e.Table)} AS x WHERE {where}", values, ct);
            counts[0]++;
            await EnqueueFor(db, sql, e.Table, now, MemoryProjectionOperation.Delete, clock, queued, ct);
        }
    }

    // Rows that point to another row of the same list (a superseding record, a merge target): the referenced one first when
    // restoring, the referrer first when deleting. Order inside the same table only; other tables are ordered by depth.
    private static List<LedgerEntry> SelfOrdered(List<LedgerEntry> rows, Func<LedgerEntry, string?> image, IReadOnlyList<ForeignKey> keys, bool referrerFirst)
    {
        static string Key(string table, string id) => table + "|" + id;
        var parents = keys.Where(k => k.ChildTable == k.ParentTable).ToLookup(k => k.ChildTable, k => k.ChildColumn);
        var byId = new Dictionary<string, LedgerEntry>(StringComparer.Ordinal);
        foreach (var e in rows)
            if (parents.Contains(e.Table) && image(e) is { } json && AdminSql.ValueOf(json, "Id") is { } id) byId[Key(e.Table, id)] = e;
        var result = new List<LedgerEntry>();
        var seen = new HashSet<LedgerEntry>(ReferenceEqualityComparer.Instance);
        void Visit(LedgerEntry first)
        {
            // Explicit stack: a long chain of versions must not exhaust the call stack. A cycle stops at the row already seen.
            var stack = new Stack<(LedgerEntry Row, bool Ready)>([(first, false)]);
            while (stack.TryPop(out var top))
            {
                if (top.Ready) { result.Add(top.Row); continue; }
                if (!seen.Add(top.Row)) continue;
                stack.Push((top.Row, true));
                if (image(top.Row) is { } json)
                    foreach (var column in parents[top.Row.Table])
                        if (AdminSql.ValueOf(json, column) is { } target && byId.TryGetValue(Key(top.Row.Table, target), out var parent) && !seen.Contains(parent))
                            stack.Push((parent, false));
            }
        }
        // Referenced rows first; the deletion order is that same walk, backwards.
        foreach (var e in referrerFirst ? Enumerable.Reverse(rows) : rows) Visit(e);
        if (referrerFirst) result.Reverse();
        return result;
    }

    private static async Task RestoreAsync(AegisDbContext db, AdminSql sql, RestrictionGuard guard, LedgerEntry e, TimeProvider clock,
        HashSet<string> queued, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var before = e.Before!;
        if (await sql.CurrentRowAsync(e.Table, e.Key, ct) is not null) { kept.Add(new KeptRow(e.Table, e.Key, "exists_now")); return; }
        var reason = await guard.ProblemAsync(e.Table, before, ct) ?? await ReferenceProblemAsync(sql, e.Table, before, ct);
        if (reason is not null) { kept.Add(new KeptRow(e.Table, e.Key, reason)); return; }
        var values = new List<string> { before };
        await sql.ExecuteAsync($"INSERT INTO {MemorySnapshotReader.Ident(e.Table)} SELECT (jsonb_populate_record(NULL::{MemorySnapshotReader.Ident(e.Table)}, " +
            "CAST(@p0 AS jsonb))).*", values, ct);
        counts[1]++;
        await EnqueueFor(db, sql, e.Table, before, MemoryProjectionOperation.Upsert, clock, queued, ct);
    }

    private static async Task UndoUpdateAsync(AegisDbContext db, AdminSql sql, RestrictionGuard guard, LedgerEntry e, TimeProvider clock,
        HashSet<string> queued, List<KeptRow> kept, int[] counts, CancellationToken ct)
    {
        var now = await sql.CurrentRowAsync(e.Table, e.Key, ct);
        if (now is null) { kept.Add(new KeptRow(e.Table, e.Key, "missing_now")); return; }
        if (now != e.After) { kept.Add(new KeptRow(e.Table, e.Key, "changed_after_run")); return; }
        var reason = await guard.ProblemAsync(e.Table, e.Before!, ct) ?? await ReferenceProblemAsync(sql, e.Table, e.Before!, ct);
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
            var forgotten = await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records x WHERE x.\"LineageId\" = CAST(CAST(@p0 AS jsonb) #>> '{}' AS uuid) " +
                "AND x.\"ForgottenAt\" IS NOT NULL)", values, ct);
            if (forgotten == "True") return "lineage_forgotten";
            if (IsActiveRecord(table, rowJson))
            {
                var newer = await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records x WHERE x.\"LineageId\" = CAST(CAST(@p0 AS jsonb) #>> '{}' AS uuid) " +
                    "AND x.\"Status\" = 'Active' AND x.\"Id\" <> CAST(CAST(@p1 AS jsonb) #>> '{}' AS uuid))", [lineage, ValueOfRaw(rowJson, "Id")!], ct);
                if (newer == "True") return "newer_version_kept";
            }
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
        return await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_records x WHERE x.\"Id\" = CAST(CAST(@p0 AS jsonb) #>> '{}' AS uuid) " +
            "AND x.\"ForgottenAt\" IS NOT NULL)", values, ct) == "True";
    }

    private static string? ValueOfRaw(string rowJson, string column)
    {
        using var document = JsonDocument.Parse(rowJson);
        return document.RootElement.TryGetProperty(column, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : null;
    }

    private static bool IsActiveRecord(string table, string rowJson) =>
        table == "memory_records" && JsonDocument.Parse(rowJson).RootElement.GetProperty("Status").GetString() == "Active";

    private static async Task EnqueueFor(AegisDbContext db, AdminSql sql, string table, string rowJson, MemoryProjectionOperation operation,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        if (table is not ("memory_records" or "memory_entities" or "memory_relations")) return;
        using var document = JsonDocument.Parse(rowJson);
        var id = Guid.Parse(document.RootElement.GetProperty("Id").GetString()!);
        var revision = document.RootElement.GetProperty("Revision").GetInt32();
        // Jobs of a row that leaves, or of revisions that no longer exist, would block the same revision when it is written again.
        await sql.DropJobsAsync(table, id, operation == MemoryProjectionOperation.Delete ? 0 : revision, ct);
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
