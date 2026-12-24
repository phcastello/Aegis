// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Data;
using System.Data.Common;
using System.Text.Json;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

public enum LedgerState { Confirmed, Interrupted, Reverted, Running, Inconsistent }

public sealed record LedgerCheck(string Run, int Sequence, string Kind, LedgerState State, string Reason);

public static class LedgerRecovery
{
    // Known transaction id: pg_xact_status decides. Unknown (restored elsewhere, or truncated): the rows decide.
    // A ledger whose state is Inconsistent needs a person; nothing here repairs it.
    public static async Task<IReadOnlyList<LedgerCheck>> ClassifyAsync(AegisDbContext db, string stateDir, bool writeMissingDone, CancellationToken ct)
    {
        var ledgers = LedgerStore.ListLedgers(stateDir);
        if (ledgers.Count == 0) return [];
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open) await connection.OpenAsync(ct);
        var current = await MemorySnapshotReader.TakeAsync(connection, null, ct);
        var identity = await LedgerIdentity.ReadAsync(connection, ct);

        var results = new List<(LedgerCheck Check, LedgerDocument? Doc)>();
        foreach (var (run, sequence, path) in ledgers)
        {
            LedgerDocument doc;
            try { doc = LedgerStore.Read(path); }
            catch (Exception error) when (error is InvalidDataException or IOException or JsonException)
            {
                results.Add((new LedgerCheck(run, sequence, "unknown", LedgerState.Inconsistent, error.Message), null));
                continue;
            }
            var (state, reason) = await ClassifyOneAsync(connection, doc, current, identity, ct);
            var hasDone = File.Exists(LedgerStore.DonePath(stateDir, run, sequence));
            if (state == LedgerState.Confirmed && !hasDone && writeMissingDone)
            {
                LedgerStore.MarkDone(stateDir, run, sequence, doc.Xid ?? "");
                hasDone = true;
                reason += "; .done written";
            }
            // A .done file without a commit is a lie: report it, do not trust it.
            if (hasDone && state is LedgerState.Interrupted or LedgerState.Running)
            {
                state = LedgerState.Inconsistent;
                reason = "done marker without a commit";
            }
            results.Add((new LedgerCheck(run, sequence, doc.Kind, state, reason), doc));
        }

        // A confirmed revert marks the ledgers of the run it undid as Reverted.
        var reverted = results.Where(r => r.Doc is { Kind: "revert", Reverts: not null } && r.Check.State == LedgerState.Confirmed)
            .Select(r => r.Doc!.Reverts!).ToHashSet(StringComparer.Ordinal);
        return results.Select(r => reverted.Contains(r.Check.Run) && r.Check.State == LedgerState.Confirmed
            ? r.Check with { State = LedgerState.Reverted, Reason = "undone by a confirmed revert" }
            : r.Check).ToList();
    }

    private static async Task<(LedgerState State, string Reason)> ClassifyOneAsync(DbConnection connection, LedgerDocument doc,
        MemorySnapshot current, (string? SystemIdentifier, string? DatabaseOid) identity, CancellationToken ct)
    {
        // An id counts only when this very server and database wrote it (a restore elsewhere reuses ids for other transactions).
        var sameServer = doc.Context is { SystemIdentifier: not null, DatabaseOid: not null } written &&
            written.SystemIdentifier == identity.SystemIdentifier && written.DatabaseOid == identity.DatabaseOid;
        if (sameServer && doc.Xid is { } xid && ulong.TryParse(xid, out _))
        {
            // pg_xact_status raises an error for an id at or beyond the next one: that id is unknown here, so the rows decide.
            var status = await ScalarTextOrNullAsync(connection,
                $"SELECT CASE WHEN CAST('{xid}' AS xid8) < pg_snapshot_xmax(pg_current_snapshot()) THEN pg_xact_status(CAST('{xid}' AS xid8)) END", ct);
            switch (status)
            {
                case "committed": return (LedgerState.Confirmed, "commit found in pg_xact_status");
                case "aborted": return (LedgerState.Interrupted, "rolled back: never applied");
                case "in progress": return (LedgerState.Running, "transaction still in progress");
            }
        }
        var entries = LedgerStore.Entries(doc);
        string? Now(LedgerEntry e) => current.Rows.TryGetValue(new RowRef(e.Table, e.Key), out var row) ? row : null;
        if (entries.All(e => Now(e) == e.After)) return (LedgerState.Confirmed, "rows match the after images");
        if (entries.All(e => Now(e) == e.Before)) return (LedgerState.Interrupted, "rows match the before images: never applied");
        return (LedgerState.Inconsistent, "rows match neither image");
    }

    private static async Task<string?> ScalarTextOrNullAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(ct);
        return value is null or DBNull ? null : (string)value;
    }
}
