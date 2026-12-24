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

        // Read only when a transaction id cannot be checked here: a memory restored on another server.
        Dictionary<RowRef, List<(string Ledger, string? After)>>? afters = null;
        bool otherAfter(LedgerDocument doc, RowRef row, string? now)
        {
            if (afters is null)
            {
                afters = [];
                foreach (var (run, sequence, path) in ledgers.Where(l => File.Exists(LedgerStore.DonePath(stateDir, l.Run, l.Sequence))))
                    foreach (var e in LedgerStore.Entries(LedgerStore.Read(path)))
                    {
                        var key = new RowRef(e.Table, e.Key);
                        if (!afters.TryGetValue(key, out var list)) afters[key] = list = [];
                        list.Add((run + "/" + sequence, e.After));
                    }
            }
            return afters.TryGetValue(row, out var known) && known.Any(k => k.Ledger != doc.Run + "/" + doc.Sequence && k.After == now);
        }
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
            var hasDone = File.Exists(LedgerStore.DonePath(stateDir, run, sequence));
            var (state, reason) = await ClassifyOneAsync(connection, doc, current, identity, hasDone, otherAfter, ct);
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
        MemorySnapshot current, (string? SystemIdentifier, string? DatabaseOid) identity,
        bool hasDone, Func<LedgerDocument, RowRef, string?, bool> otherAfter, CancellationToken ct)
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
        // The workers change the queue after the commit, so its rows prove nothing.
        var entries = LedgerStore.Entries(doc).Where(e => e.Table != MemoryFingerprint.ExcludedTable).ToList();
        string? Now(LedgerEntry e) => current.Rows.TryGetValue(new RowRef(e.Table, e.Key), out var row) ? row : null;
        if (entries.All(e => Now(e) == e.After)) return (LedgerState.Confirmed, "rows match the after images");
        // The done marker is written after the commit and travels with the backup. Later runs change the rows, so other images are
        // normal; only rows that all stand as before this run, with no other run to explain it, say that the memory is older than it.
        if (hasDone)
            return entries.All(e => Now(e) == e.Before) && !entries.Any(e => otherAfter(doc, new RowRef(e.Table, e.Key), Now(e)))
                ? (LedgerState.Inconsistent, "done marker, but the rows are as before the run")
                : (LedgerState.Confirmed, "done marker; the rows changed since");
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
