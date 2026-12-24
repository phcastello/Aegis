// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aegis.MemoryAdmin;

// What an external id became, as told by the provenance file; Final is null when maintenance deleted it.
public sealed record ProvenanceClaim(string Ext, string Sha, string Outcome, string Run, Guid? Id, Guid? Final, bool Remapped);

public sealed record ProvenanceRemap(Guid From, Guid? To, string Kind, string Reason, string Run, bool Reimport);

// <state>/provenance/<owner id>/<provider>.jsonl: append-only facts, with a .sha256 beside it. Lines are held in memory until
// Flush, so a dry run can read the file and see its own earlier blocks without writing anything.
// shortcut: Flush rewrites the file and then the .sha256; a crash between the two refuses the next run until a person checks the folder.
public sealed class ProvenanceStore
{
    public const string Format = "aegis-provenance-1";
    private static readonly HashSet<string> Imported = new(StringComparer.Ordinal) { "created", "reinforced" };

    private readonly string path;
    private readonly string owner;
    private readonly string provider;
    private readonly List<string> lines = [];
    private readonly List<string> pending = [];
    private readonly Dictionary<string, JsonElement> claims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<JsonElement>> evidence = new(StringComparer.Ordinal);
    private readonly HashSet<string> evidenceKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> entities = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ProvenanceRemap> remaps = new();
    private readonly HashSet<string> blocks = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> ownIds = [];
    private readonly HashSet<string> conflicts = new(StringComparer.Ordinal);
    private readonly HashSet<string> evidenceLines = new(StringComparer.Ordinal);
    private readonly HashSet<string> aliasLines = new(StringComparer.Ordinal);
    private readonly HashSet<string> linkLines = new(StringComparer.Ordinal);
    private bool existed;

    private ProvenanceStore(string path, string owner, string provider)
    {
        this.path = path; this.owner = owner; this.provider = provider;
    }

    public string Owner => owner;
    public string Provider => provider;

    public static string FilePath(string stateDir, Guid owner, string provider) =>
        Path.Combine(stateDir, "provenance", owner.ToString("N"), SafeName(provider) + ".jsonl");

    private static string SafeName(string provider)
    {
        if (provider.Length == 0 || provider.IndexOfAny(['/', '\\']) >= 0 || provider.Contains("..", StringComparison.Ordinal))
            throw new AdminRefusedException("provider is not a plain name");
        return provider;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // Reads and checks the file. A missing pair is a new provenance; one file without the other, or a changed one, is refused.
    public static ProvenanceStore Load(string stateDir, Guid owner, string provider)
    {
        var path = FilePath(stateDir, owner, provider);
        var store = new ProvenanceStore(path, owner.ToString("N"), provider);
        var hasFile = File.Exists(path);
        var hasSha = File.Exists(ShaPath(path));
        if (!hasFile && !hasSha) return store;
        if (!hasFile) throw new AdminRefusedException("provenance file is missing but its .sha256 exists: restore the state folder from the backup");
        var shaPath = ShaPath(path);
        if (!File.Exists(shaPath)) throw new AdminRefusedException("provenance file has no .sha256: restore the state folder from the backup");
        var bytes = File.ReadAllBytes(path);
        if (!string.Equals(Sha(bytes), File.ReadAllText(shaPath).Trim(), StringComparison.OrdinalIgnoreCase))
            throw new AdminRefusedException("provenance file does not match its .sha256: restore the state folder from the backup");
        store.existed = true;
        var first = true;
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            if (first)
            {
                first = false;
                if (Str(doc.RootElement, "format") != Format) throw new AdminRefusedException("provenance format is not " + Format);
            }
            store.lines.Add(line);
            store.Index(doc.RootElement.Clone());
        }
        return store;
    }

    private static string ShaPath(string path) => path[..^".jsonl".Length] + ".sha256";

    public bool Exists => existed;
    public void Persist() => FlushAll();
    public bool HasPending => pending.Count > 0;
    public bool BlockSeen(string run, int sequence) => blocks.Contains(run + "/" + sequence);

    // ---- Reading ----

    public ProvenanceClaim? FindClaim(string ext)
    {
        if (!claims.TryGetValue(ext, out var line) || !Imported.Contains(Str(line, "outcome") ?? "")) return null;
        var id = Guid.TryParse(Str(line, "id"), out var g) ? g : (Guid?)null;
        if (id is null) return null;
        var (final, remapped, reimport) = Follow(id.Value);
        if (reimport) return null;
        return new ProvenanceClaim(ext, Str(line, "sha") ?? "", Str(line, "outcome")!, Str(line, "run") ?? "", id, final, remapped);
    }

    // True when the claim line exists with any outcome (held, refused...), whatever came of it.
    public bool KnowsClaimLine(string ext) => claims.ContainsKey(ext);

    public Guid? FindEntity(string ext)
    {
        if (!entities.TryGetValue(ext, out var line) || !Guid.TryParse(Str(line, "id"), out var id)) return null;
        var (final, _, reimport) = Follow(id);
        return reimport ? null : final;
    }

    public bool KnowsEntity(string ext) => entities.TryGetValue(ext, out var line) && Guid.TryParse(Str(line, "id"), out _);

    public bool KnowsEvidence(string claimExt, string conversation, string message) =>
        evidenceKeys.Contains(EvidenceKey(claimExt, conversation, message));

    // True when this importer created the local claim: it is not "a record the importer did not create".
    public bool IsOwnClaim(Guid id) => ownIds.Contains(id);

    // Follows A -> B -> ... until a row with no remap. Deleted ends with null; "reimport" marks a revert that undid the import.
    private (Guid? Final, bool Remapped, bool Reimport) Follow(Guid id)
    {
        Guid? current = id;
        var remapped = false;
        for (var step = 0; step < 32 && current is { } c && remaps.TryGetValue(c, out var remap); step++)
        {
            if (remap.Reimport) return (null, true, true);
            remapped = true;
            current = remap.To;
        }
        return (current, remapped, false);
    }

    public IReadOnlyList<ProvenanceRemap> Chain(Guid id)
    {
        var chain = new List<ProvenanceRemap>();
        Guid? current = id;
        for (var step = 0; step < 32 && current is { } c && remaps.TryGetValue(c, out var remap); step++)
        {
            chain.Add(remap);
            current = remap.To;
        }
        return chain;
    }

    // ---- Writing (in memory until Flush) ----

    private static string EvidenceKey(string claimExt, string conversation, string message) => claimExt + "\u001f" + conversation + "\u001f" + message;

    private void Add(Dictionary<string, object?> fields, string run)
    {
        fields["run"] = run;
        var line = JsonSerializer.Serialize(fields);
        using var doc = JsonDocument.Parse(line);
        Index(doc.RootElement.Clone());
        pending.Add(line);
    }

    // The same line written after a revert is news: it says that the row exists again.
    private bool Reverted(Guid? id) => id is { } known && remaps.TryGetValue(known, out var remap) && remap.Reimport;

    public void Claim(string run, string ext, string sha, Guid? id, string outcome, string? reason)
    {
        // The same fact is not written twice: a held claim that is held again for the same reason adds nothing.
        var same = outcome == "conflict" ? conflicts.Contains(ext + "\u001f" + sha) :
            claims.TryGetValue(ext, out var last) && Str(last, "sha") == sha && Str(last, "outcome") == outcome &&
            Str(last, "id") == id?.ToString() && Str(last, "reason") == reason && !Reverted(id);
        if (same) return;
        Add(new() { ["t"] = "claim", ["ext"] = ext, ["sha"] = sha, ["id"] = id?.ToString(), ["outcome"] = outcome, ["reason"] = reason }, run);
    }

    public void Evidence(string run, string claimExt, string conversation, string message, string digest, long sourceTime, Guid? id, string outcome)
    {
        if (!evidenceLines.Add(EvidenceKey(claimExt, conversation, message) + "\u001f" + outcome)) return;
        AddEvidenceLine(run, claimExt, conversation, message, digest, sourceTime, id, outcome);
    }

    private void AddEvidenceLine(string run, string claimExt, string conversation, string message, string digest, long sourceTime, Guid? id, string outcome) =>
        Add(new() { ["t"] = "evidence", ["claim"] = claimExt, ["conversation"] = conversation, ["message"] = message, ["digest"] = digest,
            ["source_time"] = sourceTime, ["id"] = id?.ToString(), ["outcome"] = outcome }, run);

    public void Entity(string run, string ext, string name, Guid? id, string outcome)
    {
        if (entities.TryGetValue(ext, out var last) && Str(last, "id") == id?.ToString() && Str(last, "outcome") == outcome && !Reverted(id)) return;
        Add(new() { ["t"] = "entity", ["ext"] = ext, ["name"] = name, ["id"] = id?.ToString(), ["outcome"] = outcome }, run);
    }

    public void Alias(string run, string entityExt, string surface, string? scope, string outcome)
    {
        if (!aliasLines.Add(entityExt + "\u001f" + surface + "\u001f" + outcome)) return;
        Add(new() { ["t"] = "alias", ["entity"] = entityExt, ["surface"] = surface, ["scope"] = scope, ["outcome"] = outcome }, run);
    }

    public void Link(string run, string newer, string effect, string older, string outcome)
    {
        if (!linkLines.Add(newer + "\u001f" + effect + "\u001f" + older + "\u001f" + outcome)) return;
        Add(new() { ["t"] = "link", ["newer"] = newer, ["effect"] = effect, ["older"] = older, ["outcome"] = outcome }, run);
    }

    public void Remap(string run, string kind, Guid from, Guid? to, string reason, bool reimport = false) =>
        Add(new() { ["t"] = "remap", ["kind"] = kind, ["from"] = from.ToString(), ["to"] = to?.ToString(), ["reason"] = reason, ["reimport"] = reimport }, run);

    // A revert removed these evidence rows: their keys are free again, and a claim that was only reinforced by them is not imported any more.
    public void EvidenceReverted(string run, IReadOnlySet<Guid> deleted)
    {
        var gone = evidence.SelectMany(e => e.Value.Select(l => (Ext: e.Key, Line: l)))
            .Where(x => Str(x.Line, "outcome") == "created" && Guid.TryParse(Str(x.Line, "id"), out var id) && deleted.Contains(id)).ToList();
        foreach (var (ext, line) in gone)
        {
            AddEvidenceLine(run, ext, Str(line, "conversation") ?? "", Str(line, "message") ?? "", Str(line, "digest") ?? "",
                line.TryGetProperty("source_time", out var t) ? t.GetInt64() : 0, Guid.Parse(Str(line, "id")!), "reverted");
            if (claims.TryGetValue(ext, out var claim) && Str(claim, "outcome") == "reinforced")
                Claim(run, ext, Str(claim, "sha") ?? "", null, "reverted", "reinforcement_reverted");
        }
    }

    public void Restore(string run, Guid id) => Add(new() { ["t"] = "restore", ["id"] = id.ToString() }, run);

    private void Index(JsonElement line)
    {
        switch (Str(line, "t"))
        {
            case "claim":
                var ext = Str(line, "ext") ?? "";
                if (Str(line, "outcome") == "conflict") { conflicts.Add(ext + "\u001f" + Str(line, "sha")); break; }
                claims[ext] = line;
                if (Guid.TryParse(Str(line, "id"), out var id))
                {
                    if (Str(line, "outcome") == "created")
                    {
                        remaps.Remove(id); // created again after a revert: the old remap no longer applies
                        ownIds.Add(id);
                    }
                }
                break;
            case "evidence":
                var claim = Str(line, "claim") ?? "";
                if (!evidence.TryGetValue(claim, out var list)) evidence[claim] = list = [];
                list.Add(line);
                var key = EvidenceKey(claim, Str(line, "conversation") ?? "", Str(line, "message") ?? "");
                evidenceLines.Add(key + "\u001f" + Str(line, "outcome"));
                if (Str(line, "outcome") is "created" or "existing") evidenceKeys.Add(key);
                else if (Str(line, "outcome") == "reverted")
                {
                    evidenceKeys.Remove(key);
                    evidenceLines.Remove(key + "\u001fcreated");
                    evidenceLines.Remove(key + "\u001fexisting");
                }
                break;
            case "entity":
                entities[Str(line, "ext") ?? ""] = line;
                if (Str(line, "outcome") == "created" && Guid.TryParse(Str(line, "id"), out var entityId) && Reverted(entityId)) remaps.Remove(entityId);
                break;
            case "remap":
                if (Guid.TryParse(Str(line, "from"), out var from))
                    remaps[from] = new ProvenanceRemap(from, Guid.TryParse(Str(line, "to"), out var to) ? to : null, Str(line, "kind") ?? "",
                        Str(line, "reason") ?? "", Str(line, "run") ?? "", line.TryGetProperty("reimport", out var r) && r.ValueKind == JsonValueKind.True);
                break;
            case "alias":
                aliasLines.Add((Str(line, "entity") ?? "") + "\u001f" + Str(line, "surface") + "\u001f" + Str(line, "outcome"));
                break;
            case "link":
                linkLines.Add((Str(line, "newer") ?? "") + "\u001f" + Str(line, "effect") + "\u001f" + Str(line, "older") + "\u001f" + Str(line, "outcome"));
                break;
            case "restore":
                if (Guid.TryParse(Str(line, "id"), out var restored)) remaps.Remove(restored);
                break;
            case "block":
                blocks.Add((Str(line, "run") ?? "") + "/" + (line.TryGetProperty("seq", out var s) ? s.GetInt32() : 0));
                break;
        }
    }

    // ---- Persistence ----

    public void DiscardPending()
    {
        // The index is rebuilt from what the file already holds; the unflushed lines were never confirmed.
        var keep = lines.ToList();
        pending.Clear();
        ResetIndex();
        foreach (var line in keep) { using var doc = JsonDocument.Parse(line); Index(doc.RootElement.Clone()); }
    }

    private void ResetIndex()
    {
        conflicts.Clear(); evidenceLines.Clear(); aliasLines.Clear(); linkLines.Clear();
        claims.Clear(); evidence.Clear(); evidenceKeys.Clear(); entities.Clear(); remaps.Clear(); blocks.Clear(); ownIds.Clear();
    }

    public IReadOnlyList<string> TakePending() => pending.ToList();

    // Appends the pending lines (and the block marker) and rewrites the .sha256. Only called after the block is confirmed.
    public void Flush(string run, int sequence)
    {
        var marker = JsonSerializer.Serialize(new Dictionary<string, object?> { ["t"] = "block", ["run"] = run, ["seq"] = sequence });
        using (var doc = JsonDocument.Parse(marker)) Index(doc.RootElement.Clone());
        pending.Add(marker);
        FlushAll();
    }

    private void FlushAll()
    {
        if (pending.Count == 0) return;
        var all = new List<string>();
        if (lines.Count == 0)
            all.Add(JsonSerializer.Serialize(new Dictionary<string, object?> { ["format"] = Format, ["owner"] = owner, ["provider"] = provider }));
        all.AddRange(lines);
        all.AddRange(pending);
        var content = string.Join('\n', all) + "\n";
        LedgerStore.WriteAtomic(path, content);
        LedgerStore.WriteAtomic(ShaPath(path), Sha(Encoding.UTF8.GetBytes(content)));
        if (lines.Count == 0) lines.Add(all[0]);
        lines.AddRange(pending);
        pending.Clear();
        existed = true;
    }

    // ---- Block files: the lines of a block are written before its commit, so recover can complete them ----

    public static string BlockPath(string stateDir, string run, int sequence) =>
        Path.Combine(LedgerStore.RunDirectory(stateDir, run), $"provenance-{sequence:D4}.json");

    public void WriteBlockFile(string stateDir, string run, int sequence) =>
        LedgerStore.WriteAtomic(BlockPath(stateDir, run, sequence), JsonSerializer.Serialize(
            new { owner, provider, run, sequence, lines = pending }));

    private sealed record BlockFile(string Owner, string Provider, string Run, int Sequence, List<string> Lines);

    private static BlockFile? ReadBlockFile(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<BlockFile>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception error) when (error is JsonException or IOException) { return null; }
    }

    // Confirmed blocks whose lines are not in the file yet: their commit is certain, so the facts are true.
    public static IEnumerable<(string Run, int Sequence)> ConfirmedBlocks(IReadOnlyList<LedgerCheck> checks) =>
        checks.Where(c => c.State is LedgerState.Confirmed or LedgerState.Reverted).Select(c => (c.Run, c.Sequence));

    // Adds the lines of confirmed blocks of this owner and provider that the file lacks (in memory; Flush persists them).
    public void Absorb(string stateDir, IReadOnlyList<LedgerCheck> checks)
    {
        foreach (var (run, sequence) in ConfirmedBlocks(checks).OrderBy(b => File.GetLastWriteTimeUtc(BlockPath(stateDir, b.Run, b.Sequence))))
        {
            var blockPath = BlockPath(stateDir, run, sequence);
            if (!File.Exists(blockPath) || BlockSeen(run, sequence)) continue;
            var block = ReadBlockFile(blockPath);
            if (block is null || block.Owner != owner || block.Provider != provider) continue;
            foreach (var line in block.Lines)
            {
                using var doc = JsonDocument.Parse(line);
                Index(doc.RootElement.Clone());
                pending.Add(line);
            }
            var marker = JsonSerializer.Serialize(new Dictionary<string, object?> { ["t"] = "block", ["run"] = run, ["seq"] = sequence });
            using var markerDoc = JsonDocument.Parse(marker);
            Index(markerDoc.RootElement.Clone());
            pending.Add(marker);
        }
    }

    // recover: completes every provenance file that lacks the lines of a confirmed block.
    public static int CompleteAll(string stateDir, IReadOnlyList<LedgerCheck> checks)
    {
        var done = 0;
        foreach (var group in ConfirmedBlocks(checks)
            .Select(b => (Block: b, File: ReadBlockFile(BlockPath(stateDir, b.Run, b.Sequence))))
            .Where(x => x.File is not null).GroupBy(x => (x.File!.Owner, x.File.Provider)))
        {
            var store = Load(stateDir, Guid.ParseExact(group.Key.Owner, "N"), group.Key.Provider);
            store.Absorb(stateDir, checks);
            if (store.HasPending) { store.FlushAll(); done++; }
        }
        return done;
    }

    // ---- trace ----

    public static IReadOnlyList<object> Trace(string stateDir, string idOrPrefix)
    {
        var results = new List<object>();
        var root = Path.Combine(stateDir, "provenance");
        if (!Directory.Exists(root)) return results;
        foreach (var file in Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var ownerName = Path.GetFileName(Path.GetDirectoryName(file))!;
            var provider = Path.GetFileNameWithoutExtension(file);
            if (!Guid.TryParseExact(ownerName, "N", out var owner)) continue;
            var store = Load(stateDir, owner, provider);
            foreach (var (ext, line) in store.claims)
            {
                if (!Guid.TryParse(Str(line, "id"), out var local)) continue;
                var chain = store.Chain(local);
                var final = chain.Count > 0 ? chain[^1].To : local;
                var matches = new[] { local.ToString(), final?.ToString() }.Concat(chain.Select(c => c.To?.ToString()))
                    .Any(g => g is not null && (g.StartsWith(idOrPrefix, StringComparison.OrdinalIgnoreCase)));
                if (!matches) continue;
                results.Add(new
                {
                    owner = ownerName, provider, ext, run = Str(line, "run"), outcome = Str(line, "outcome"), reason = Str(line, "reason"),
                    content_sha256 = Str(line, "sha"), local_id = local, current_id = final,
                    evidence = store.evidence.GetValueOrDefault(ext)?.Select(e => new
                    {
                        conversation = Str(e, "conversation"), message = Str(e, "message"), digest = Str(e, "digest"),
                        source_time = e.TryGetProperty("source_time", out var t) ? t.GetInt64() : 0, id = Str(e, "id"), outcome = Str(e, "outcome"),
                    }).ToList(),
                    remaps = chain.Select(c => new { from = c.From, to = c.To, reason = c.Reason, run = c.Run }).ToList(),
                });
            }
        }
        return results;
    }

    // ---- remaps made by edit and revert, from the real diff of their ledger ----

    // Writes, in every provenance file that knows one of the rows, what maintenance did to it. Only called after a confirmed commit.
    public static int RecordLedgerRemaps(string stateDir, string run, IReadOnlyList<LedgerEntry> entries,
        IReadOnlyDictionary<Guid, Guid?> mergeTargets, bool reverting)
    {
        var root = Path.Combine(stateDir, "provenance");
        if (!Directory.Exists(root)) return 0;
        var changed = 0;
        foreach (var file in Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (!Guid.TryParseExact(Path.GetFileName(Path.GetDirectoryName(file)), "N", out var owner)) continue;
            var store = Load(stateDir, owner, Path.GetFileNameWithoutExtension(file));
            if (reverting)
                store.EvidenceReverted(run, entries.Where(e => e.Table == "memory_evidence" && e.Op == LedgerOp.Deleted)
                    .Select(e => KeyId(e.Key)).OfType<Guid>().ToHashSet());
            foreach (var entry in entries)
            {
                var kind = entry.Table == "memory_records" ? "claim" : entry.Table == "memory_entities" ? "entity" : null;
                if (kind is null || KeyId(entry.Key) is not { } id || !store.Mentions(id)) continue;
                if (reverting)
                {
                    // A row removed by the revert is gone and may be imported again; a row put back, or un-superseded, is as before.
                    if (entry.Op == LedgerOp.Deleted) store.Remap(run, kind, id, null, "reverted", reimport: true);
                    else if (store.remaps.ContainsKey(id) && (entry.Op == LedgerOp.Inserted ||
                        Pointer(entry.Before, kind) is not null && Pointer(entry.After, kind) is null))
                        store.Restore(run, id);
                    continue;
                }
                if (entry.Op == LedgerOp.Deleted) store.Remap(run, kind, id, mergeTargets.GetValueOrDefault(id), mergeTargets.ContainsKey(id) ? "merged" : "deleted");
                else if (entry.Op == LedgerOp.Updated && Pointer(entry.Before, kind) is null && Pointer(entry.After, kind) is { } to)
                    store.Remap(run, kind, id, to, kind == "claim" ? "rewritten" : "merged");
            }
            if (store.HasPending) { store.FlushAll(); changed++; }
        }
        return changed;
    }

    // A ledger key is the JSON array of the primary key columns.
    public static Guid? KeyId(string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(key);
            return doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() == 1 &&
                Guid.TryParse(doc.RootElement[0].GetString(), out var id) ? id : null;
        }
        catch (JsonException) { return null; }
    }

    private bool Mentions(Guid id) =>
        remaps.ContainsKey(id) || claims.Values.Concat(entities.Values).Any(l => Str(l, "id") == id.ToString()) ||
        remaps.Values.Any(r => r.To == id);

    private static Guid? Pointer(string? json, string kind)
    {
        if (json is null) return null;
        using var doc = JsonDocument.Parse(json);
        return Guid.TryParse(Str(doc.RootElement, kind == "claim" ? "SupersededById" : "MergedIntoId"), out var id) ? id : null;
    }

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
