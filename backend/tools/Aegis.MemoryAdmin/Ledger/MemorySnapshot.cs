// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Data.Common;
using System.Security.Cryptography;
using System.Text;

namespace Aegis.MemoryAdmin;

// Every memory_* table of the current schema: primary key (jsonb array text) -> row as jsonb text.
// The ledger is the difference between two snapshots, so raw SQL, cascades and the queue are covered too.
public sealed record MemorySnapshot(IReadOnlyDictionary<RowRef, string> Rows, IReadOnlyDictionary<string, string[]> PrimaryKeys);

public readonly record struct RowRef(string Table, string Key);

public enum LedgerOp { Inserted, Updated, Deleted }

// Before and After are jsonb text of the whole row; null means the row did not exist on that side.
public sealed record LedgerEntry(string Table, string Key, string? Before, string? After)
{
    public LedgerOp Op => Before is null ? LedgerOp.Inserted : After is null ? LedgerOp.Deleted : LedgerOp.Updated;
}

public static class MemorySnapshotReader
{
    // pg_catalog, not information_schema: the views check privileges per object and get slow on a catalog with many schemas.
    private const string TablesSql = "SELECT c.relname::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
        "WHERE n.nspname = current_schema() AND c.relkind = 'r' AND left(c.relname::text, 7) = 'memory_' ORDER BY 1";
    private const string PrimaryKeysSql = "SELECT cl.relname::text, a.attname::text FROM pg_constraint c " +
        "JOIN pg_class cl ON cl.oid = c.conrelid JOIN pg_namespace n ON n.oid = cl.relnamespace " +
        "JOIN unnest(c.conkey) WITH ORDINALITY AS k(attnum, ord) ON true " +
        "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum " +
        "WHERE c.contype = 'p' AND n.nspname = current_schema() AND left(cl.relname::text, 7) = 'memory_' ORDER BY cl.relname, k.ord";

    // The caller opens the connection and passes its transaction when it has one.
    public static async Task<MemorySnapshot> TakeAsync(DbConnection connection, DbTransaction? transaction, CancellationToken ct)
    {
        var tables = await ReadStringsAsync(connection, transaction, TablesSql, ct);
        var pairs = await ReadPairsAsync(connection, transaction, PrimaryKeysSql, ct);
        var keys = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (table, column) in pairs)
            keys[table] = keys.TryGetValue(table, out var list) ? [.. list, column] : [column];
        var missing = tables.Where(t => !keys.ContainsKey(t)).ToList();
        if (missing.Count > 0) throw new InvalidOperationException("Tabela de memória sem chave primária: " + missing[0]);

        var rows = new Dictionary<RowRef, string>();
        foreach (var table in tables)
        {
            var columns = string.Join(",", keys[table].Select(Literal));
            var sql = $"SELECT (SELECT jsonb_agg(to_jsonb(t) -> k.c ORDER BY k.o) FROM unnest(ARRAY[{columns}]::text[]) WITH ORDINALITY AS k(c, o))::text, " +
                $"to_jsonb(t)::text FROM {Ident(table)} t";
            foreach (var (key, row) in await ReadPairsAsync(connection, transaction, sql, ct))
                rows[new RowRef(table, key)] = row;
        }
        return new MemorySnapshot(rows, keys);
    }

    public static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
    public static string Ident(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static async Task<List<string>> ReadStringsAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<string>();
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    // Two text columns per row. The first one is read as a text, the second as a text too.
    private static async Task<List<(string, string)>> ReadPairsAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<(string, string)>();
        while (await reader.ReadAsync(ct))
            result.Add((reader.GetString(0), reader.IsDBNull(1) ? "" : reader.GetString(1)));
        return result;
    }
}

public static class MemoryLedgerDiff
{
    public static IReadOnlyList<LedgerEntry> Between(MemorySnapshot before, MemorySnapshot after)
    {
        var entries = new List<LedgerEntry>();
        foreach (var (row, json) in before.Rows)
        {
            if (!after.Rows.TryGetValue(row, out var now)) entries.Add(new LedgerEntry(row.Table, row.Key, json, null));
            else if (now != json) entries.Add(new LedgerEntry(row.Table, row.Key, json, now));
        }
        foreach (var (row, json) in after.Rows)
            if (!before.Rows.ContainsKey(row)) entries.Add(new LedgerEntry(row.Table, row.Key, null, json));
        return entries.OrderBy(e => e.Table, StringComparer.Ordinal).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
    }
}

// Count and md5 of every table except projection jobs (their queue moves on its own). A dry run records it; apply must match it.
public static class MemoryFingerprint
{
    public const string ExcludedTable = "memory_projection_jobs";

    public static IReadOnlyDictionary<string, string> Of(MemorySnapshot snapshot)
    {
        var byTable = snapshot.Rows.GroupBy(r => r.Key.Table, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in snapshot.PrimaryKeys.Keys.Where(t => t != ExcludedTable))
        {
            var rows = byTable.TryGetValue(table, out var list) ? list.OrderBy(r => r.Key.Key, StringComparer.Ordinal).ToList() : [];
            var text = new StringBuilder();
            foreach (var row in rows) text.Append(row.Key.Key).Append('\u001f').Append(row.Value).Append('\u001e');
            result[table] = rows.Count + ":" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
        }
        return result;
    }

    // Tables whose value differs or that exist on only one side.
    public static IReadOnlyList<string> Differences(IReadOnlyDictionary<string, string> recorded, IReadOnlyDictionary<string, string> current) =>
        recorded.Keys.Union(current.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Where(t => recorded.GetValueOrDefault(t) != current.GetValueOrDefault(t)).ToList();
}
