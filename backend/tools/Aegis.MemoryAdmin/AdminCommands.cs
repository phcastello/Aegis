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
    public const string Usage = "Usage: Aegis.MemoryAdmin status|recover --state <dir> | edit <plan.json> --state <dir> [--apply] | " +
        "import <batch-dir> --provider <name> --decisions <file> [--only <file>] --state <dir> [--apply] | " +
        "revert <run id> --state <dir> [--apply]. ask is not available in this build.";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static async Task<int> RunAsync(string[] args, string connectionString, TimeProvider clock, TextWriter output, CancellationToken ct)
    {
        var positional = new List<string>();
        string? state = null, provider = null, decisions = null, only = null;
        var apply = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--state" && i + 1 < args.Length) state = args[++i];
            else if (args[i] == "--provider" && i + 1 < args.Length) provider = args[++i];
            else if (args[i] == "--decisions" && i + 1 < args.Length) decisions = args[++i];
            else if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
            else if (args[i] == "--apply") apply = true;
            else if (args[i].StartsWith("--", StringComparison.Ordinal)) return Fail(output, "unknown option");
            else positional.Add(args[i]);
        }
        if (positional.Count == 0) return Fail(output, Usage);
        if (positional[0] == "ask") return Fail(output, "ask is not available in this build");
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
                output.WriteLine(JsonSerializer.Serialize(new { runs = checks }, Json));
                return checks.Any(c => c.State == LedgerState.Inconsistent) ? 1 : 0;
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
                output.WriteLine(JsonSerializer.Serialize(new { mode = "apply", run, committed = done.Result.Committed,
                    counts = Counts(done.Result.Entries), log = done.Log }, Json));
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
                output.WriteLine(JsonSerializer.Serialize(new { mode = "apply", run = revertRun, committed = done.Committed,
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
                    output.WriteLine(JsonSerializer.Serialize(new { mode = "dry-run", inputHash = hash, counts = dry.Counts }, Json));
                    return 0;
                }
                var record = DryRunGuard.Load(stateDir, hash);
                string? Gate(MemorySnapshot before) => DryRunGuard.CheckApply(record, MemoryFingerprint.Of(before));
                // Apply runs the dry run again first: a pending decision or a changed state refuses the whole import.
                var precheck = await StagingImport.RunAsync(db, stateDir, input, "dry-" + Guid.NewGuid().ToString("N"), true, clock, Gate, ct);
                if (precheck.Counts.GetValueOrDefault("needs_decision") > 0)
                    throw new AdminRefusedException("import refused: decisions are still needed");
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
