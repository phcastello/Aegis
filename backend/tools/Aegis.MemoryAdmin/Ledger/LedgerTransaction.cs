// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Data.Common;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aegis.MemoryAdmin;

public enum LedgerFailPoint { None, AfterPreparedBeforeCommit, AfterCommitBeforeDone }

// Simulates a process crash at a protocol point (tests only).
public sealed class SimulatedCrashException(LedgerFailPoint point) : Exception("Falha simulada: " + point);

public sealed record LedgerBlock(string StateDir, string Run, int Sequence, string Kind, string? Reverts, bool DryRun,
    LedgerFailPoint FailAt = LedgerFailPoint.None);

// Fingerprint is taken before the work, so apply can compare it with the dry run that preceded it.
public sealed record LedgerTxResult(IReadOnlyDictionary<string, string> Fingerprint, IReadOnlyList<LedgerEntry> Entries,
    string? Xid, bool Committed);

public static class LedgerTransaction
{
    // Same advisory lock as MemoryStore.WriteAsync: memory writes stay serialized.
    private const string Lock = "SELECT pg_advisory_xact_lock(6080, 1)";

    // work runs inside the transaction, after the first snapshot. It may add EF rows and run raw SQL; both are
    // seen by the second snapshot, which is taken after SaveChanges. A dry run rolls back and writes no file.
    public static async Task<LedgerTxResult> ExecuteAsync(AegisDbContext db, LedgerBlock block, Func<MemorySnapshot, Task> work, CancellationToken ct)
    {
        // Read outside the transaction: a refused catalog function would abort it.
        await db.Database.OpenConnectionAsync(ct);
        var (systemId, databaseOid) = await LedgerIdentity.ReadAsync(db.Database.GetDbConnection(), ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(Lock, ct);
        var connection = db.Database.GetDbConnection();
        var dbTransaction = db.Database.CurrentTransaction!.GetDbTransaction();

        var before = await MemorySnapshotReader.TakeAsync(connection, dbTransaction, ct);
        await work(before);
        await db.SaveChangesAsync(ct);
        var after = await MemorySnapshotReader.TakeAsync(connection, dbTransaction, ct);
        var entries = MemoryLedgerDiff.Between(before, after);
        var fingerprint = MemoryFingerprint.Of(before);

        if (block.DryRun)
        {
            await transaction.RollbackAsync(ct);
            return new LedgerTxResult(fingerprint, entries, null, false);
        }

        var xid = await ScalarTextAsync(connection, dbTransaction, "SELECT pg_current_xact_id()::text", ct);
        var context = new LedgerContext(systemId, databaseOid, KeysOf(before, "memory_restrictions"), KeysOf(before, "memory_context_exclusions"));
        LedgerStore.WritePrepared(block.StateDir, block.Run, block.Sequence, block.Kind, xid, block.Reverts, entries, context);
        if (block.FailAt == LedgerFailPoint.AfterPreparedBeforeCommit) throw new SimulatedCrashException(block.FailAt);
        await transaction.CommitAsync(ct);
        if (block.FailAt == LedgerFailPoint.AfterCommitBeforeDone) throw new SimulatedCrashException(block.FailAt);
        LedgerStore.MarkDone(block.StateDir, block.Run, block.Sequence, xid);
        return new LedgerTxResult(fingerprint, entries, xid, true);
    }

    private static List<string> KeysOf(MemorySnapshot snapshot, string table) =>
        snapshot.Rows.Keys.Where(r => r.Table == table).Select(r => r.Key).Order(StringComparer.Ordinal).ToList();

    private static async Task<string> ScalarTextAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return (string?)await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Consulta sem resultado.");
    }
}

// The server and database that own a transaction id. Both are null when the role may not read them: the id is then not trusted.
public static class LedgerIdentity
{
    public static async Task<(string? SystemIdentifier, string? DatabaseOid)> ReadAsync(DbConnection connection, CancellationToken ct)
    {
        async Task<string?> One(string sql)
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                return (await command.ExecuteScalarAsync(ct))?.ToString();
            }
            catch (Npgsql.PostgresException) { return null; }
        }
        return (await One("SELECT system_identifier::text FROM pg_control_system()"),
            await One("SELECT oid::text FROM pg_database WHERE datname = current_database()"));
    }
}
