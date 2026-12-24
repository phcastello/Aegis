// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Collections.Concurrent;
namespace Aegis.Application.Memory;

// Word stems of the claims already read by this process. A question is compared with every active claim, and splitting
// all of them again on each turn cost more than the whole voice budget. Holds nothing that the last search did not load.
public static class MemoryStemCache
{
    private static readonly ConcurrentDictionary<Guid, (string Content, IReadOnlySet<string> Stems)> Entries = new();

    public static IReadOnlySet<string> Get(Guid id, string content)
    {
        if (Entries.TryGetValue(id, out var known) && known.Content == content) return known.Stems;
        var stems = MemoryQueryTerms.Stems(content);
        Entries[id] = (content, stems);
        return stems;
    }

    // Forgotten, corrected and deleted claims leave the process as soon as the next search no longer loads them.
    public static void KeepOnly(IReadOnlySet<Guid> ids)
    {
        foreach (var id in Entries.Keys)
            if (!ids.Contains(id)) Entries.TryRemove(id, out _);
    }
}
