// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.RegularExpressions;
using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

public static class MemoryEntityMentions
{
    // Claim ingestion: every name the text carries, short ones and homonyms alike. The model tells people apart from their facts.
    public static async Task<IReadOnlyList<MemoryEntity>> FindAllAsync(IMemoryStore store, string text, int limit, CancellationToken ct)
    {
        var haystack = MemoryText.Normalize(text, Math.Max(200, text.Length));
        var names = await store.ListEntityNamesAsync(ct);
        return names.Select(x => (x.Entity, Normalized: MemoryText.Normalize(x.Name, 200)))
            .Where(x => x.Normalized.Length > 0 && Regex.IsMatch(haystack,
                $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(x.Normalized)}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant))
            .OrderByDescending(x => x.Normalized.Length).ThenBy(x => x.Normalized, StringComparer.Ordinal)
            .Select(x => x.Entity).DistinctBy(x => x.Id).Take(limit).ToArray();
    }

    public static async Task<IReadOnlyList<MemoryEntity>> FindAsync(IMemoryStore store, string text, int limit, CancellationToken ct)
    {
        var haystack = MemoryText.Normalize(text, Math.Max(200, text.Length));
        var names = await store.ListEntityNamesAsync(ct);
        var matches = names.Select(x => (x.Entity, Normalized: MemoryText.Normalize(x.Name, 200)))
            .Where(x => x.Normalized.Length >= 4 && Regex.IsMatch(haystack,
                $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(x.Normalized)}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant))
            .OrderByDescending(x => x.Normalized.Length).ThenBy(x => x.Normalized, StringComparer.Ordinal).ToArray();
        var ambiguousNames = matches.GroupBy(x => x.Normalized).Where(x => x.Select(y => y.Entity.Id).Distinct().Count() > 1)
            .Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        return matches.Where(x => !ambiguousNames.Contains(x.Normalized)).Select(x => x.Entity)
            .DistinctBy(x => x.Id).Take(limit).ToArray();
    }
}
