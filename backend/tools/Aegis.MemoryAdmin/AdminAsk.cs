// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Diagnostics;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;

namespace Aegis.MemoryAdmin;

// Read-only: runs the real retriever without semantic search over questions read from stdin (never from arguments,
// so texts do not land in the shell history). Without show it prints only status, ids, counts and timings.
public static class AdminAsk
{
    public sealed record Question(string Text, string? About, IReadOnlyList<string>? Recent);

    public static IReadOnlyList<Question> ReadQuestions(TextReader input)
    {
        var questions = new List<Question>();
        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(text.GetString()))
                throw new InvalidDataException("each question line needs a text");
            var recent = root.TryGetProperty("recent", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : null;
            questions.Add(new(text.GetString()!, root.TryGetProperty("about", out var a) ? a.GetString() : null, recent));
        }
        return questions;
    }

    public static async Task<object> RunAsync(AegisDbContext db, IReadOnlyList<Question> questions, bool aboutOwner, int repeat, bool show,
        TimeProvider clock, CancellationToken ct)
    {
        var retriever = new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions(), clock);
        var timings = new List<double>();
        var results = new List<object>();
        foreach (var question in questions)
        {
            MemoryClaimSearchResult? last = null;
            for (var i = 0; i < Math.Max(1, repeat); i++)
            {
                var watch = Stopwatch.StartNew();
                last = await retriever.SearchAsync(new([question.Text], question.Recent ?? [], aboutOwner ? "owner" : question.About, null, null, 12, 3500,
                    AllowEmbedding: false), ct);
                timings.Add(watch.Elapsed.TotalMilliseconds);
            }
            results.Add(show
                ? (object)new { status = last!.Status, ids = last.Items.Select(x => x.Id), count = last.Items.Count, homonyms = last.Homonyms, lines = last.Items.Select(x => x.Line) }
                : new { status = last!.Status, ids = last.Items.Select(x => x.Id), count = last.Items.Count, homonyms = last.Homonyms.Count, lines = (IEnumerable<string>?)null });
        }
        return new { semantic = "off", questions = results.Count, runs = timings.Count, p50_ms = Percentile(timings, 0.5), p95_ms = Percentile(timings, 0.95), results };
    }

    public static double Percentile(List<double> values, double q)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(x => x).ToList();
        return Math.Round(sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(q * sorted.Count) - 1)], 1);
    }
}
