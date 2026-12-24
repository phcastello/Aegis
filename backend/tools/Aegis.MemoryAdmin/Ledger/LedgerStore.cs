// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aegis.MemoryAdmin;

// One ledger file per committed block. "prepared" is written before COMMIT; ".done" only after it.
// A file alone never proves a commit: recover asks PostgreSQL (pg_xact_status) or compares the rows.
// Which server wrote the ledger (an xid means nothing on another one) and which restrictions and message exclusions
// already existed when the block began: whatever is not in these lists was created after the run and revert respects it.
public sealed record LedgerContext(string? SystemIdentifier, string? DatabaseOid, IReadOnlyList<string>? Restrictions, IReadOnlyList<string>? Exclusions);

public sealed record LedgerDocument(string Run, int Sequence, string Kind, string State, string? Xid, string? Reverts,
    string EntriesSha256, string Entries, LedgerContext? Context = null);

public static class LedgerStore
{
    public const string Format = "aegis-memory-ledger-1";

    private sealed record EntryDto(string Table, string Key, string? Before, string? After);
    private sealed record FileDto(string Format, string Run, int Sequence, string Kind, string State, string? Xid, string? Reverts,
        string EntriesSha256, string Entries, LedgerContext? Context);

    public static string RunDirectory(string stateDir, string run) => Path.Combine(stateDir, "runs", run);
    public static string LedgerPath(string stateDir, string run, int sequence) =>
        Path.Combine(RunDirectory(stateDir, run), $"ledger-{sequence:0000}.json");
    public static string DonePath(string stateDir, string run, int sequence) =>
        Path.Combine(RunDirectory(stateDir, run), $"ledger-{sequence:0000}.done");

    public static void WritePrepared(string stateDir, string run, int sequence, string kind, string xid, string? reverts,
        IReadOnlyList<LedgerEntry> entries, LedgerContext? context = null)
    {
        var entriesJson = JsonSerializer.Serialize(entries.Select(e => new EntryDto(e.Table, e.Key, e.Before, e.After)));
        var doc = new FileDto(Format, run, sequence, kind, "prepared", xid, reverts, Sha(entriesJson), entriesJson, context);
        WriteAtomic(LedgerPath(stateDir, run, sequence), JsonSerializer.Serialize(doc));
    }

    public static void MarkDone(string stateDir, string run, int sequence, string xid) =>
        WriteAtomic(DonePath(stateDir, run, sequence), xid + "\n");

    // Reads the file and checks its checksum. A changed file is reported, never trusted.
    public static LedgerDocument Read(string path)
    {
        var dto = JsonSerializer.Deserialize<FileDto>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Ledger ilegível: " + Path.GetFileName(path));
        if (dto.Format != Format) throw new InvalidDataException("Formato de ledger desconhecido.");
        if (Sha(dto.Entries) != dto.EntriesSha256) throw new InvalidDataException("Checksum do ledger não confere: " + Path.GetFileName(path));
        return new LedgerDocument(dto.Run, dto.Sequence, dto.Kind, dto.State, dto.Xid, dto.Reverts, dto.EntriesSha256, dto.Entries, dto.Context);
    }

    public static IReadOnlyList<LedgerEntry> Entries(LedgerDocument document) =>
        (JsonSerializer.Deserialize<List<EntryDto>>(document.Entries) ?? [])
        .Select(e => new LedgerEntry(e.Table, e.Key, e.Before, e.After)).ToList();

    // Every ledger file of every run, with its run id and sequence number, in run and sequence order.
    public static IReadOnlyList<(string Run, int Sequence, string Path)> ListLedgers(string stateDir)
    {
        var runs = Path.Combine(stateDir, "runs");
        if (!Directory.Exists(runs)) return [];
        var result = new List<(string, int, string)>();
        foreach (var dir in Directory.GetDirectories(runs).OrderBy(d => d, StringComparer.Ordinal))
            foreach (var file in Directory.GetFiles(dir, "ledger-*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var digits = Path.GetFileNameWithoutExtension(file).Substring("ledger-".Length);
                if (int.TryParse(digits, out var sequence)) result.Add((Path.GetFileName(dir), sequence, file));
            }
        return result;
    }

    public static void EnsurePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // Temp file, flush to disk, rename, then flush the directory. Files are private (600).
    public static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        EnsurePrivateDirectory(dir);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(content));
            stream.Flush(true);
        }
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
        // shortcut: directory fsync is best effort; some filesystems refuse it, and the rename itself is already durable on them.
        try { using var handle = File.OpenHandle(dir, FileMode.Open, FileAccess.Read); RandomAccess.FlushToDisk(handle); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
