// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aegis.MemoryAdmin;

public sealed record DryRunRecord(string InputHash, IReadOnlyDictionary<string, string> Fingerprint, DateTimeOffset CreatedAt);

// A dry run records the input hash and the fingerprint of the state it saw. Apply needs both to match.
public static class DryRunGuard
{
    // The command name and every input, each prefixed with its length, so no two inputs can blur together.
    public static string InputHash(string command, params byte[][] inputs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var name = Encoding.UTF8.GetBytes(command);
        hash.AppendData(BitConverter.GetBytes(name.Length));
        hash.AppendData(name);
        foreach (var input in inputs)
        {
            hash.AppendData(BitConverter.GetBytes(input.Length));
            hash.AppendData(input);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static string RecordPath(string stateDir, string inputHash) => Path.Combine(stateDir, "dryruns", inputHash + ".json");

    public static void Save(string stateDir, DryRunRecord record) =>
        LedgerStore.WriteAtomic(RecordPath(stateDir, record.InputHash), JsonSerializer.Serialize(record));

    public static DryRunRecord? Load(string stateDir, string inputHash)
    {
        var path = RecordPath(stateDir, inputHash);
        return File.Exists(path) ? JsonSerializer.Deserialize<DryRunRecord>(File.ReadAllText(path)) : null;
    }

    // Null when apply may proceed. Otherwise the reason, naming the tables that changed since the dry run.
    public static string? CheckApply(DryRunRecord? record, IReadOnlyDictionary<string, string> current)
    {
        if (record is null) return "no dry run with the same input: run the dry run first";
        var changed = MemoryFingerprint.Differences(record.Fingerprint, current);
        return changed.Count == 0 ? null : "state changed since the dry run in: " + string.Join(", ", changed) + "; run a new dry run";
    }
}
