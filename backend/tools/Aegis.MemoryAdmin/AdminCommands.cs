// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

// Argument handling and the dry run / apply flow. Output is JSON with counts and ids, never memory texts.
public static class AdminCommands
{
    public const string Usage = "Usage: Aegis.MemoryAdmin check [--show] | status|recover --state <dir> | edit <plan.json> --state <dir> [--apply] | " +
        "import <batch-dir> --provider <name> --decisions <file> [--only <file>] --state <dir> [--apply] | " +
        "revert <run id> --state <dir> [--apply] | trace <local claim id> --state <dir> | ask [--about-owner] [--repeat N] [--show] (one JSON question per line on stdin; no state needed).";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static async Task<int> RunAsync(string[] args, string connectionString, TimeProvider clock, TextWriter output, CancellationToken ct, TextReader? stdin = null)
    {
        var positional = new List<string>();
        string? state = null, provider = null, decisions = null, only = null;
        var apply = false;
        var aboutOwner = false;
        var show = false;
        var repeat = 1;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--state" && i + 1 < args.Length) state = args[++i];
            else if (args[i] == "--provider" && i + 1 < args.Length) provider = args[++i];
            else if (args[i] == "--decisions" && i + 1 < args.Length) decisions = args[++i];
            else if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
            else if (args[i] == "--apply") apply = true;
            else if (args[i] == "--about-owner") aboutOwner = true;
            else if (args[i] == "--show") show = true;
            else if (args[i] == "--repeat" && i + 1 < args.Length && int.TryParse(args[++i], out var n) && n is >= 1 and <= 10_000) repeat = n;
            else if (args[i].StartsWith("--", StringComparison.Ordinal)) return Fail(output, "unknown option");
            else positional.Add(args[i]);
        }
        if (positional.Count == 0) return Fail(output, Usage);
        if (positional[0] == "ask" && positional.Count == 1)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return Fail(output, Usage);
            await using var askDb = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseNpgsql(connectionString).Options);
            var questions = AdminAsk.ReadQuestions(stdin ?? Console.In);
            output.WriteLine(JsonSerializer.Serialize(await AdminAsk.RunAsync(askDb, questions, aboutOwner, repeat, show, clock, ct), Json));
            return 0;
        }
        if (positional[0] == "check" && positional.Count == 1)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return Fail(output, Usage);
            await using var checkDb = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseNpgsql(connectionString).Options);
            output.WriteLine(JsonSerializer.Serialize(await AdminCheck.RunAsync(checkDb, show, clock, ct), Json));
            return 0;
        }
        if (state is null || string.IsNullOrWhiteSpace(connectionString)) return Fail(output, Usage);

        var stateDir = Path.GetFullPath(state);
        LedgerStore.EnsurePrivateDirectory(stateDir);
        await using var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseNpgsql(connectionString).Options);

        switch (positional[0])
        {
            case "status" when positional.Count == 1:
            {
                var checks = await LedgerRecovery.ClassifyAsync(db, stateDir, writeMissingDone: false, ct);
                var snapshot = await CurrentSnapshotAsync(db, ct);
                output.WriteLine(JsonSerializer.Serialize(new { fingerprint = MemoryFingerprint.Of(snapshot), runs = checks }, Json));
                return 0;
            }
            case "recover" when positional.Count == 1:
            {
                var checks = await LedgerRecovery.ClassifyAsync(db, stateDir, writeMissingDone: true, ct);
                var completed = ProvenanceStore.CompleteAll(stateDir, checks);
                output.WriteLine(JsonSerializer.Serialize(new { runs = checks, provenance_completed = completed }, Json));
                return checks.Any(c => c.State == LedgerState.Inconsistent) ? 1 : 0;
            }
            case "trace" when positional.Count == 2:
            {
                output.WriteLine(JsonSerializer.Serialize(new { claims = ProvenanceStore.Trace(stateDir, positional[1]) }, Json));
                return 0;
            }
            case "edit" when positional.Count == 2:
            {
                var plan = await File.ReadAllBytesAsync(positional[1], ct);
                var ops = MemoryEdit.ParseOps(plan);
                var hash = DryRunGuard.InputHash("edit", plan);
                if (!apply)
                {
                    var dry = await MemoryEdit.RunAsync(db, stateDir, "dry-" + Guid.NewGuid().ToString("N"), ops, true, clock, null, ct);
                    RecordDryRun(stateDir, hash, dry.Result, dry.Log, clock, output);
                    return 0;
                }
                var record = DryRunGuard.Load(stateDir, hash);
                var run = Guid.NewGuid().ToString("N");
                var done = await MemoryEdit.RunAsync(db, stateDir, run, ops, false, clock,
                    before => DryRunGuard.CheckApply(record, MemoryFingerprint.Of(before)), ct);
                var remapped = done.Result.Committed ? ProvenanceStore.RecordLedgerRemaps(stateDir, run, done.Result.Entries,
                    await MergeTargetsAsync(db, ops, done.Result.Entries, ct), reverting: false) : 0;
                output.WriteLine(JsonSerializer.Serialize(new { mode = "apply", run, committed = done.Result.Committed,
                    counts = Counts(done.Result.Entries), log = done.Log, provenance_files = remapped }, Json));
                return 0;
            }
            case "revert" when positional.Count == 2:
            {
                var target = positional[1];
                var hash = DryRunGuard.InputHash("revert", Encoding.UTF8.GetBytes(target));
                if (!apply)
                {
                    var dry = await MemoryRevert.RunAsync(db, stateDir, target, "dry-" + Guid.NewGuid().ToString("N"), true, clock, null, ct);
                    DryRunGuard.Save(stateDir, new DryRunRecord(hash, dry.Fingerprint, clock.GetUtcNow()));
                    output.WriteLine(JsonSerializer.Serialize(new { mode = "dry-run", inputHash = hash, counts = Counts(dry.Entries),
                        removed = dry.Removed, restored = dry.Restored, changed = dry.Changed, absent = dry.Absent, kept = dry.Kept }, Json));
                    return 0;
                }
                var record = DryRunGuard.Load(stateDir, hash);
                var revertRun = Guid.NewGuid().ToString("N");
                var done = await MemoryRevert.RunAsync(db, stateDir, target, revertRun, false, clock,
                    before => DryRunGuard.CheckApply(record, MemoryFingerprint.Of(before)), ct);
                var revertRemapped = done.Committed ? ProvenanceStore.RecordLedgerRemaps(stateDir, revertRun, done.Entries,
                    new Dictionary<Guid, Guid?>(), reverting: true) : 0;
                output.WriteLine(JsonSerializer.Serialize(new { mode = "apply", run = revertRun, committed = done.Committed, provenance_files = revertRemapped,
                    removed = done.Removed, restored = done.Restored, changed = done.Changed, absent = done.Absent, kept = done.Kept,
                    counts = Counts(done.Entries) }, Json));
                return 0;
            }
            case "import" when positional.Count == 2 && provider is not null && decisions is not null:
            {
                var input = new StagingInput(positional[1], provider, decisions, only);
                var batchFiles = new[] { File.ReadAllBytes(Path.Combine(input.BatchDir, "lote.jsonl")),
                    File.ReadAllBytes(Path.Combine(input.BatchDir, "manifesto.json")), File.ReadAllBytes(decisions), Encoding.UTF8.GetBytes(provider),
                    only is null ? Array.Empty<byte>() : File.ReadAllBytes(only) };
                var hash = DryRunGuard.InputHash("import", batchFiles);
                if (!apply)
                {
                    var dry = await StagingImport.RunAsync(db, stateDir, input, "dry-" + Guid.NewGuid().ToString("N"), true, clock, null, ct);
                    DryRunGuard.Save(stateDir, new DryRunRecord(hash, dry.Fingerprint, clock.GetUtcNow()));
                    // The plan file is the only place with memory texts: what needs a decision, held items and candidate pairs.
                    LedgerStore.WriteAtomic(Path.Combine(stateDir, "plans", hash + ".json"),
                        JsonSerializer.Serialize(new { inputHash = hash, counts = dry.Counts, plan = dry.Plan }, Json));
                    output.WriteLine(JsonSerializer.Serialize(new { mode = "dry-run", inputHash = hash, counts = dry.Counts }, Json));
                    return 0;
                }
                // The record is the dry run, or the state left by the last confirmed block of an interrupted import.
                var record = DryRunGuard.Load(stateDir, hash);
                input = input with { InputHash = hash };
                string? Gate(MemorySnapshot before)
                {
                    var current = MemoryFingerprint.Of(before);
                    // An interrupted import may continue from the state any of its own blocks left.
                    return StagingImport.AcceptsProgress(stateDir, hash, current) && record is not null ? null : DryRunGuard.CheckApply(record, current);
                }
                // Apply runs the dry run again first: a pending decision or a changed state refuses the whole import.
                var precheck = await StagingImport.RunAsync(db, stateDir, input, "dry-" + Guid.NewGuid().ToString("N"), true, clock, Gate, ct);
                if (precheck.Counts.GetValueOrDefault("needs_decision") > 0)
                    throw new AdminRefusedException("import refused: decisions are still needed");
                if (precheck.Counts.GetValueOrDefault("provenance_missing") > 0)
                    throw new AdminRefusedException("import refused: rows of this batch exist but the provenance file does not know them; restore it");
                var importRun = Guid.NewGuid().ToString("N");
                var done = await StagingImport.RunAsync(db, stateDir, input, importRun, false, clock, Gate, ct);
                output.WriteLine(JsonSerializer.Serialize(new { mode = "apply", run = importRun, committed = done.Committed, counts = done.Counts }, Json));
                return 0;
            }
            default:
                return Fail(output, Usage);
        }
    }

    private static void RecordDryRun(string stateDir, string hash, LedgerTxResult result, IReadOnlyList<string> log, TimeProvider clock, TextWriter output)
    {
        DryRunGuard.Save(stateDir, new DryRunRecord(hash, result.Fingerprint, clock.GetUtcNow()));
        // The plan file keeps ids and counts for the operator; it never holds memory texts.
        LedgerStore.WriteAtomic(Path.Combine(stateDir, "plans", hash + ".json"),
            JsonSerializer.Serialize(new { inputHash = hash, counts = Counts(result.Entries), log }));
        output.WriteLine(JsonSerializer.Serialize(new { mode = "dry-run", inputHash = hash, operations = log.Count,
            counts = Counts(result.Entries) }, Json));
    }

    // merge-claim and merge-entity delete the source: where it went comes from the plan, resolved against the rows.
    private static async Task<Dictionary<Guid, Guid?>> MergeTargetsAsync(AegisDbContext db, IReadOnlyList<JsonElement> ops,
        IReadOnlyList<LedgerEntry> entries, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid?>();
        foreach (var op in ops.Where(o => o.GetProperty("op").GetString() is "merge-claim" or "merge-entity"))
        {
            var claim = op.GetProperty("op").GetString() == "merge-claim";
            var table = claim ? "memory_records" : "memory_entities";
            var from = op.TryGetProperty("id", out var f) ? f.GetString() ?? "" : "";
            var into = op.TryGetProperty("into", out var t) ? t.GetString() ?? "" : "";
            var gone = entries.Where(e => e.Table == table && e.Op == LedgerOp.Deleted).Select(e => ProvenanceStore.KeyId(e.Key))
                .Where(i => i is not null && i.ToString()!.StartsWith(from, StringComparison.OrdinalIgnoreCase)).Select(i => i!.Value).ToList();
            // shortcut: a target given as "@key" (created in the same plan) is not resolved here; the remap then has no target.
            var all = claim ? await db.MemoryRecords.AsNoTracking().Select(r => r.Id).ToListAsync(ct)
                : await db.MemoryEntities.AsNoTracking().Select(r => r.Id).ToListAsync(ct);
            var target = into.StartsWith('@') || into.Length < 8 ? null
                : all.Where(i => i.ToString().StartsWith(into, StringComparison.OrdinalIgnoreCase)).Select(i => (Guid?)i).SingleOrDefault();
            foreach (var id in gone) result[id] = target;
        }
        return result;
    }

    private static Dictionary<string, int> Counts(IReadOnlyList<LedgerEntry> entries) =>
        entries.GroupBy(e => e.Table + ":" + e.Op, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    private static async Task<MemorySnapshot> CurrentSnapshotAsync(AegisDbContext db, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
        return await MemorySnapshotReader.TakeAsync(connection, null, ct);
    }

    private static int Fail(TextWriter output, string message)
    {
        output.WriteLine(message);
        return 2;
    }
}
