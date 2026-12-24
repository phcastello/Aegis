// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aegis.MemoryAdmin;

// FailAtBlock/FailPoint simulate a crash in tests; InputHash lets a real run record its progress for the apply guard.
public sealed record StagingInput(string BatchDir, string Provider, string DecisionsPath, string? OnlyPath,
    int FailAtBlock = 0, LedgerFailPoint FailPoint = LedgerFailPoint.None, string? InputHash = null);

// One line of the plan file: what the operator has to look at, with the texts (the plan file is private).
public sealed record PlanItem(string Kind, string Ref, string? Reason, string? Text, object? Detail = null);

public sealed record StagingResult(IReadOnlyDictionary<string, int> Counts, IReadOnlyDictionary<string, string> Fingerprint, bool Committed,
    IReadOnlyList<PlanItem>? Plan = null);

// Imports a batch of format aegis-staging-1. Checks run before any write. Claims go in blocks of 100, one ledger transaction each.
public static partial class StagingImport
{
    public const string Format = "aegis-staging-1";
    private const int BlockSize = 100;
    private static readonly HashSet<string> Tables = new(StringComparer.Ordinal)
        { "conversation", "source", "entity", "claim", "participant", "evidence", "relation", "alias", "link" };
    private static readonly HashSet<string> EffectKinds = new(StringComparer.Ordinal) { "Refines", "PartlyRealizes", "Realizes" };

    public static Guid NameGuid(params string[] parts)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts)))[..16];
        // Guid(byte[]) keeps the version nibble in byte 7 (the high byte of the third group).
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    // Runs the whole import. Dry run: all blocks in one transaction that is rolled back. Apply: one transaction per block.
    public static async Task<StagingResult> RunAsync(AegisDbContext db, string stateDir, StagingInput input, string run, bool dryRun,
        TimeProvider clock, Func<MemorySnapshot, string?>? gate, CancellationToken ct)
    {
        var batch = LoadBatch(input.BatchDir);
        var decisions = ParseDecisions(await File.ReadAllBytesAsync(input.DecisionsPath, ct));
        var only = input.OnlyPath is null ? null : (await File.ReadAllLinesAsync(input.OnlyPath, ct))
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        var chunks = batch.Claims.Where(c => only is null || only.Contains(Str(c, "id") ?? "")).Chunk(BlockSize).ToList();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var plan = new List<PlanItem>();
        var now = clock.GetUtcNow();

        var owners = await db.MemoryEntities.AsNoTracking().Where(e => e.IsOwner).Select(e => e.Id).ToListAsync(ct);
        if (owners.Count != 1) throw new AdminRefusedException("the database must have exactly one owner entity");
        // Recover first: a block that committed but never got its .done is confirmed here, and its provenance lines are completed.
        var checks = await LedgerRecovery.ClassifyAsync(db, stateDir, writeMissingDone: !dryRun, ct);
        if (checks.Any(c => c.State == LedgerState.Inconsistent)) throw new AdminRefusedException("a ledger is inconsistent: run recover; a person must look at it");
        var provenance = ProvenanceStore.Load(stateDir, owners[0], input.Provider);
        provenance.Absorb(stateDir, checks);
        if (!dryRun) provenance.Persist();

        ImportSession NewSession() => new(db, batch, decisions, input.Provider, counts, plan, provenance, run, now);

        if (dryRun)
        {
            try
            {
                var dry = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, run, 1, "import", null, true), async before =>
                {
                    if (gate?.Invoke(before) is { } refusal) throw new AdminRefusedException(refusal);
                    foreach (var chunk in chunks) await NewSession().ProcessAsync(chunk, ct);
                    await NewSession().LinksAsync(ct);
                }, ct);
                CountJobs(counts, dry.Entries);
                return new StagingResult(Sorted(counts), dry.Fingerprint, false, plan);
            }
            finally
            {
                // The rollback leaves the rows the dry run added still tracked; a real run in the same context would then conflict.
                db.ChangeTracker.Clear();
            }
        }

        IReadOnlyDictionary<string, string>? fingerprint = null;
        var gated = false;
        async Task<LedgerTxResult> BlockAsync(int sequence, Func<Task> work)
        {
            try
            {
                var result = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, run, sequence, "import", null, false,
                    input.FailAtBlock == sequence ? input.FailPoint : LedgerFailPoint.None), async before =>
                {
                    // The gate sees the state before the first block that runs, even when there are no claims at all.
                    if (!gated && gate?.Invoke(before) is { } refusal) throw new AdminRefusedException(refusal);
                    gated = true;
                    await work();
                    if (counts.GetValueOrDefault("provenance_missing") > 0)
                        throw new AdminRefusedException("rows of this batch exist but the provenance file does not know them: restore it");
                    if (input.InputHash is not null) await AddProgressAsync(db, stateDir, input.InputHash, ct);
                    provenance.WriteBlockFile(stateDir, run, sequence);
                }, ct);
                provenance.Flush(run, sequence);
                CountJobs(counts, result.Entries);
                return result;
            }
            catch
            {
                provenance.DiscardPending();
                throw;
            }
        }

        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var block = await BlockAsync(i + 1, () => NewSession().ProcessAsync(chunk, ct));
            fingerprint ??= block.Fingerprint;
        }
        var links = await BlockAsync(chunks.Count + 1, () => NewSession().LinksAsync(ct));
        if (input.InputHash is not null)
        {
            File.Delete(DryRunGuard.RecordPath(stateDir, input.InputHash));
            File.Delete(ProgressPath(stateDir, input.InputHash));
        }
        return new StagingResult(Sorted(counts), fingerprint ?? links.Fingerprint, true, plan);
    }

    // The state each block of this import leaves, saved before its commit: an interrupted import may continue from any of them,
    // because a crash after the commit leaves the state ahead of the last dry run (recover then confirms the block).
    public static string ProgressPath(string stateDir, string inputHash) => Path.Combine(stateDir, "progress", inputHash + ".json");

    public static bool AcceptsProgress(string stateDir, string inputHash, IReadOnlyDictionary<string, string> current)
    {
        var path = ProgressPath(stateDir, inputHash);
        return File.Exists(path) && (JsonSerializer.Deserialize<List<Dictionary<string, string>>>(File.ReadAllText(path)) ?? [])
            .Any(f => MemoryFingerprint.Differences(f, current).Count == 0);
    }

    private static async Task AddProgressAsync(AegisDbContext db, string stateDir, string inputHash, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        var snapshot = await MemorySnapshotReader.TakeAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction!.GetDbTransaction(), ct);
        var path = ProgressPath(stateDir, inputHash);
        var list = File.Exists(path) ? JsonSerializer.Deserialize<List<Dictionary<string, string>>>(File.ReadAllText(path)) ?? [] : [];
        list.Add(MemoryFingerprint.Of(snapshot).ToDictionary(kv => kv.Key, kv => kv.Value));
        LedgerStore.WriteAtomic(path, JsonSerializer.Serialize(list));
    }

    private static void CountJobs(Dictionary<string, int> counts, IReadOnlyList<LedgerEntry> entries)
    {
        foreach (var entry in entries.Where(e => e.Table == "memory_projection_jobs" && e.Op == LedgerOp.Inserted))
        {
            using var doc = JsonDocument.Parse(entry.After!);
            var target = Str(doc.RootElement, "ProjectionTarget") ?? "unknown";
            counts["jobs:" + target.ToLowerInvariant()] = counts.GetValueOrDefault("jobs:" + target.ToLowerInvariant()) + 1;
        }
    }

    private static IReadOnlyDictionary<string, int> Sorted(Dictionary<string, int> counts) =>
        counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    // ---- Batch loading: format, sha256 and counts are checked before anything else. ----

    public sealed class Batch
    {
        public required string StudyOnlyArea { get; init; }
        public required List<JsonElement> Claims { get; init; }
        public required Dictionary<string, JsonElement> Entities { get; init; }
        public required Dictionary<string, JsonElement> Sources { get; init; }
        public required Dictionary<string, List<JsonElement>> Participants { get; init; }
        public required Dictionary<string, List<JsonElement>> Evidence { get; init; }
        public required Dictionary<string, List<JsonElement>> Relations { get; init; }
        public required List<JsonElement> Links { get; init; }
        public required List<JsonElement> Aliases { get; init; }
        public required string OwnerExt { get; init; }
    }

    public static Batch LoadBatch(string dir)
    {
        using var manifestDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "manifesto.json")));
        var manifest = manifestDoc.RootElement;
        if (Str(manifest, "format") != Format) throw new AdminRefusedException("batch format is not " + Format);
        var lote = File.ReadAllBytes(Path.Combine(dir, "lote.jsonl"));
        var sha = Convert.ToHexString(SHA256.HashData(lote)).ToLowerInvariant();
        if (!string.Equals(sha, Str(manifest, "batch_sha256"), StringComparison.OrdinalIgnoreCase))
            throw new AdminRefusedException("batch sha256 does not match the manifest");

        var actual = new Dictionary<string, int>(StringComparer.Ordinal);
        var batch = new Batch
        {
            StudyOnlyArea = Str(manifest, "study_only_area") ?? "",
            Claims = [], Entities = new(StringComparer.Ordinal), Sources = new(StringComparer.Ordinal),
            Participants = new(StringComparer.Ordinal), Evidence = new(StringComparer.Ordinal), Relations = new(StringComparer.Ordinal),
            Links = [], Aliases = [], OwnerExt = "",
        };
        foreach (var line in Encoding.UTF8.GetString(lote).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            var table = Str(doc.RootElement, "table") ?? "";
            if (!Tables.Contains(table)) throw new AdminRefusedException("unknown table in batch: " + table);
            var row = doc.RootElement.GetProperty("row").Clone();
            actual[table] = actual.GetValueOrDefault(table) + 1;
            switch (table)
            {
                case "claim": batch.Claims.Add(row); break;
                case "entity": batch.Entities[Str(row, "id")!] = row; break;
                case "source": batch.Sources[Str(row, "id")!] = row; break;
                case "participant": Add(batch.Participants, Str(row, "claim_id")!, row); break;
                case "evidence": Add(batch.Evidence, Str(row, "claim_id")!, row); break;
                case "relation": Add(batch.Relations, Str(row, "claim_id")!, row); break;
                case "link": batch.Links.Add(row); break;
                case "alias": batch.Aliases.Add(row); break;
            }
        }
        if (manifest.TryGetProperty("table_counts", out var declared))
            foreach (var prop in declared.EnumerateObject())
                if (prop.Value.GetInt32() != actual.GetValueOrDefault(prop.Name))
                    throw new AdminRefusedException("row count of " + prop.Name + " does not match the manifest");
        var owners = batch.Entities.Where(kv => Str(kv.Value, "state") == "bind_owner").Select(kv => kv.Key).ToList();
        if (owners.Count != 1) throw new AdminRefusedException("the batch must bind exactly one owner entity");
        return new Batch
        {
            StudyOnlyArea = batch.StudyOnlyArea, Claims = batch.Claims, Entities = batch.Entities, Sources = batch.Sources,
            Participants = batch.Participants, Evidence = batch.Evidence, Relations = batch.Relations, Links = batch.Links,
            Aliases = batch.Aliases, OwnerExt = owners[0],
        };
    }

    private sealed record Decisions(Dictionary<string, string> Entities, Dictionary<string, JsonElement> Claims, HashSet<string> Aliases);

    private static Decisions ParseDecisions(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        var entities = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("entities", out var e))
            foreach (var p in e.EnumerateObject()) entities[p.Name] = p.Value.GetString() ?? "";
        var claims = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.TryGetProperty("claims", out var c))
            foreach (var p in c.EnumerateObject()) claims[p.Name] = p.Value.Clone();
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty("aliases", out var a))
            foreach (var item in a.EnumerateArray()) aliases.Add(item.GetString() ?? "");
        return new Decisions(entities, claims, aliases);
    }

    // ---- Helpers ----

    private static void Add(Dictionary<string, List<JsonElement>> map, string key, JsonElement row)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(row);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Exports keep fractions of a second; the memory only needs the second.
    private static long Lng(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (long)Math.Floor(v.GetDouble()) : throw new AdminRefusedException("missing number: " + name);

    private static IEnumerable<string> Words(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '.', ';', ':', '!', '?', '"'));

    // Accents and case are folded; symbols such as + and # are kept.
    private static string Fold(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
