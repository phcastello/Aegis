// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Data.Common;
using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

public sealed record ForeignKey(string ChildTable, string ChildColumn, string ParentTable, string ParentColumn);

// Raw SQL inside the caller's transaction. Row matching uses jsonb values, so it works for any column type.
public sealed class AdminSql(DbConnection connection, DbTransaction? transaction, MemorySnapshot snapshot, IReadOnlyList<ForeignKey> foreignKeys)
{
    public IReadOnlyList<ForeignKey> ForeignKeys => foreignKeys;

    public static async Task<IReadOnlyList<ForeignKey>> LoadForeignKeysAsync(DbConnection connection, DbTransaction? transaction, CancellationToken ct)
    {
        // pg_catalog for the same reason as the snapshot: information_schema is slow on a catalog with many schemas.
        const string sql = "SELECT cl.relname::text, a.attname::text, fcl.relname::text, fa.attname::text FROM pg_constraint c " +
            "JOIN pg_class cl ON cl.oid = c.conrelid JOIN pg_namespace n ON n.oid = cl.relnamespace " +
            "JOIN pg_class fcl ON fcl.oid = c.confrelid " +
            "JOIN unnest(c.conkey) WITH ORDINALITY AS ck(attnum, ord) ON true " +
            "JOIN unnest(c.confkey) WITH ORDINALITY AS fk(attnum, ord) ON fk.ord = ck.ord " +
            "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ck.attnum " +
            "JOIN pg_attribute fa ON fa.attrelid = c.confrelid AND fa.attnum = fk.attnum " +
            "WHERE c.contype = 'f' AND n.nspname = current_schema() AND left(cl.relname::text, 7) = 'memory_' ORDER BY 1, 2";
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<ForeignKey>();
        while (await reader.ReadAsync(ct))
            result.Add(new ForeignKey(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        return result;
    }

    public MemorySnapshot Snapshot => snapshot;

    // Table key (jsonb array text of the primary key) -> row as jsonb text, or null when the row does not exist.
    public Task<string?> CurrentRowAsync(string table, string key, CancellationToken ct)
    {
        var values = new List<string>();
        var where = Predicate(table, key, "t", values);
        return ScalarTextAsync($"SELECT to_jsonb(t)::text FROM {MemorySnapshotReader.Ident(table)} t WHERE {where}", values, ct);
    }

    // Parent value of one foreign key in a row image: its raw jsonb text, or null when the column is null.
    public static string? ValueOf(string rowJson, string column)
    {
        using var document = JsonDocument.Parse(rowJson);
        return document.RootElement.TryGetProperty(column, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : null;
    }

    public async Task<bool> ExistsAsync(string table, string column, string jsonValue, CancellationToken ct)
    {
        var values = new List<string> { jsonValue };
        var sql = $"SELECT EXISTS (SELECT 1 FROM {MemorySnapshotReader.Ident(table)} x WHERE {Matches(table, "x", column, 0)})";
        return await ScalarTextAsync(sql, values, ct) == "True";
    }

    // Primary keys (same text as the snapshot's) of the rows of `table` whose `column` holds `jsonValue`.
    public Task<List<string>> ReferrerKeysAsync(string table, string column, string jsonValue, CancellationToken ct)
    {
        var columns = string.Join(",", snapshot.PrimaryKeys[table].Select(MemorySnapshotReader.Literal));
        return ColumnTextAsync($"SELECT (SELECT jsonb_agg(to_jsonb(t) -> k.c ORDER BY k.o) FROM unnest(ARRAY[{columns}]::text[]) WITH ORDINALITY AS k(c, o))::text " +
            $"FROM {MemorySnapshotReader.Ident(table)} t WHERE {Matches(table, "t", column, 0)}", [jsonValue], ct);
    }

    // Returns the number of rows changed.
    public async Task<int> ExecuteAsync(string sql, List<string> values, CancellationToken ct)
    {
        await using var command = Command(sql, values);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<string?> ScalarTextAsync(string sql, List<string> values, CancellationToken ct)
    {
        await using var command = Command(sql, values);
        var value = await command.ExecuteScalarAsync(ct);
        return value is null or DBNull ? null : value.ToString();
    }

    public async Task<List<string>> ColumnTextAsync(string sql, List<string> values, CancellationToken ct)
    {
        await using var command = Command(sql, values);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<string>();
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    // Compares in the column's own type, so the table's indexes serve it: undoing a large import asks this once per row and per reference.
    private static string Matches(string table, string alias, string column, int parameter) =>
        $"{alias}.{MemorySnapshotReader.Ident(column)} = (jsonb_populate_record(CAST(NULL AS {MemorySnapshotReader.Ident(table)}), " +
        $"jsonb_build_object({MemorySnapshotReader.Literal(column)}, CAST(@p{parameter} AS jsonb)))).{MemorySnapshotReader.Ident(column)}";

    // Builds the condition "column = value AND ..." from the primary key values of a snapshot key.
    public string Predicate(string table, string key, string alias, List<string> values)
    {
        var columns = snapshot.PrimaryKeys[table];
        using var document = JsonDocument.Parse(key);
        var raw = document.RootElement.EnumerateArray().Select(x => x.GetRawText()).ToList();
        if (raw.Count != columns.Length) throw new InvalidDataException("Chave de linha inconsistente em " + table + ".");
        var parts = new List<string>();
        for (var i = 0; i < columns.Length; i++)
        {
            values.Add(raw[i]);
            parts.Add(Matches(table, alias, columns[i], values.Count - 1));
        }
        return string.Join(" AND ", parts);
    }

    // Projection jobs: an existing row of the same aggregate, revision and operation is requeued, never duplicated.
    public async Task EnqueueAsync(AegisDbContext db, TimeProvider clock, string table, Guid id, int revision, MemoryProjectionOperation operation,
        HashSet<string> queuedThisRun, CancellationToken ct)
    {
        var (type, targets) = table switch
        {
            // The graph worker only claims entity and relation jobs; a graph job for a claim would wait forever.
            "memory_records" => (MemoryAggregateType.MemoryRecord, new[] { MemoryProjectionTarget.Semantic }),
            "memory_entities" => (MemoryAggregateType.MemoryEntity, new[] { MemoryProjectionTarget.Graph }),
            "memory_relations" => (MemoryAggregateType.MemoryRelation, new[] { MemoryProjectionTarget.Graph }),
            _ => (MemoryAggregateType.MemoryRecord, Array.Empty<MemoryProjectionTarget>()),
        };
        foreach (var target in targets)
        {
            var key = $"{target}|{type}|{id}|{revision}|{operation}";
            if (!queuedThisRun.Add(key)) continue;
            var values = new List<string> { target.ToString(), type.ToString(), id.ToString(), revision.ToString(), operation.ToString() };
            var requeued = await ExecuteAsync("UPDATE memory_projection_jobs SET \"Status\" = 'Pending', \"NextAttemptAt\" = NULL " +
                "WHERE \"ProjectionTarget\" = @p0 AND \"AggregateType\" = @p1 AND \"AggregateId\" = CAST(@p2 AS uuid) " +
                "AND \"AggregateRevision\" = CAST(@p3 AS integer) AND \"Operation\" = @p4", values, ct);
            if (requeued == 0) db.MemoryProjectionJobs.Add(new MemoryProjectionJob(target, type, id, revision, operation, clock.GetUtcNow()));
        }
    }

    public Task<int> DropJobsAsync(string table, Guid id, int aboveRevision, CancellationToken ct)
    {
        var type = table switch
        {
            "memory_entities" => MemoryAggregateType.MemoryEntity,
            "memory_relations" => MemoryAggregateType.MemoryRelation,
            _ => MemoryAggregateType.MemoryRecord,
        };
        return ExecuteAsync("DELETE FROM memory_projection_jobs WHERE \"AggregateType\" = @p0 AND \"AggregateId\" = CAST(@p1 AS uuid) " +
            "AND \"AggregateRevision\" > CAST(@p2 AS integer)", [type.ToString(), id.ToString(), aboveRevision.ToString()], ct);
    }

    private DbCommand Command(string sql, List<string> values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        for (var i = 0; i < values.Count; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@p" + i;
            parameter.Value = values[i];
            command.Parameters.Add(parameter);
        }
        return command;
    }
}
