// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Xunit;

namespace Aegis.Application.Tests;

// Validates the synthetic Sentinel evaluation cases; the live run that uses them is a separate probe outside the repo.
public sealed class EvalCasesTests
{
    private static readonly Dictionary<string, int> ExpectedCounts = new()
    {
        ["gmail_geral"] = 30, ["gmail_contas_encomendas"] = 10, ["noticias"] = 15, ["github"] = 8,
        ["agenda"] = 8, ["tarefas"] = 10, ["chat"] = 10, ["juncao"] = 9, ["licoes"] = 13,
    };

    private static string CasesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "tests", "eval", "sentinels");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("backend/tests/eval/sentinels not found above the test output");
    }

    [Fact]
    public void EveryCaseLineIsValidAndCountsMatchTheMatrix()
    {
        var root = CasesDirectory();
        var files = Directory.GetFiles(root, "*.jsonl").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList();
        Assert.Equal(ExpectedCounts.Keys.OrderBy(n => n), files);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sentinel in ExpectedCounts.Keys)
        {
            var lines = File.ReadAllLines(Path.Combine(root, sentinel + ".jsonl")).Where(line => line.Trim().Length > 0).ToList();
            Assert.True(lines.Count == ExpectedCounts[sentinel], $"{sentinel}: {lines.Count} cases, expected {ExpectedCounts[sentinel]}");
            foreach (var line in lines)
            {
                using var document = JsonDocument.Parse(line);
                var row = document.RootElement;
                foreach (var field in new[] { "id", "sentinel", "entrada", "esperado", "motivo", "tags" })
                    Assert.True(row.TryGetProperty(field, out _), $"{sentinel}: missing {field} in {line[..Math.Min(line.Length, 80)]}");
                var id = row.GetProperty("id").GetString();
                Assert.False(string.IsNullOrWhiteSpace(id));
                Assert.True(ids.Add(id!), $"duplicate id {id}");
                Assert.Equal(sentinel, row.GetProperty("sentinel").GetString());
                Assert.Contains(row.GetProperty("esperado").GetString(), new[] { "avisar", "silencio" });
                Assert.Equal(JsonValueKind.Object, row.GetProperty("entrada").ValueKind);
                Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("motivo").GetString()));
                Assert.Equal(JsonValueKind.Array, row.GetProperty("tags").ValueKind);
            }
        }
        Assert.Equal(113, ids.Count);
    }
}
