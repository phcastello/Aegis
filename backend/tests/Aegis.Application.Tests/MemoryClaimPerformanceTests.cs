// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Xunit;

namespace Aegis.Application.Tests;

// Opt-in measurement (AEGIS_MEMORY_PERF=1) of the local claim read on a disposable database. Invented names only.
public sealed class MemoryClaimPerformanceTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [NodePostgresTests.PostgresFact]
    public Task LocalReadAtOneHundredOneThousandAndTenThousandClaims() => NodePostgresTests.WithDatabase(async create =>
    {
        if (Environment.GetEnvironmentVariable("AEGIS_MEMORY_PERF") != "1") return;
        foreach (var size in new[] { 100, 1_000, 10_000 })
        {
            await using var db = create();
            var store = new MemoryClaimStore(db);
            var pool = Math.Max(20, size / 10);
            var people = new List<MemoryEntity>();
            for (var i = 0; i < pool; i++)
            {
                var entity = new MemoryEntity($"Pessoa {size}-{i}", "pessoa", Base);
                db.MemoryEntities.Add(entity);
                people.Add(entity);
            }
            await db.SaveChangesAsync();
            var seed = System.Diagnostics.Stopwatch.StartNew();
            var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
            for (var i = 0; i < size; i++)
            {
                var a = people[(i * 7) % pool];
                var b = people[(i * 13 + 5) % pool];
                var claim = new MemoryRecord($"Pessoa {size}-{(i * 7) % pool} fez a atividade {i}", null, null, Base.AddMinutes(i), attributes);
                await store.CreateClaimAsync(claim, [new(claim.Id, a.Id, "pessoa", a.CanonicalName, null, null, MemoryParticipantLink.Resolved, Base),
                    new(claim.Id, b.Id, "pessoa", b.CanonicalName, null, null, MemoryParticipantLink.Resolved, Base)], Base.AddMinutes(i), CancellationToken.None);
            }
            seed.Stop();
            var retriever = new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);
            var reads = new List<double>();
            var searches = new List<double>();
            for (var k = 0; k < 200; k++)
            {
                var entity = people[(k * 37) % pool];
                var t = System.Diagnostics.Stopwatch.StartNew();
                await store.ClaimsForEntitiesAsync([entity.Id], Base.AddDays(60), null, 40, CancellationToken.None);
                reads.Add(t.Elapsed.TotalMilliseconds);
                t.Restart();
                await retriever.SearchAsync(new([entity.CanonicalName], [], null, Base.AddDays(60), null, 10, 4000), CancellationToken.None);
                searches.Add(t.Elapsed.TotalMilliseconds);
            }
            static string P(List<double> xs, double q) { xs.Sort(); return xs[Math.Min(xs.Count - 1, (int)Math.Ceiling(q * xs.Count) - 1)].ToString("F1", System.Globalization.CultureInfo.InvariantCulture); }
            var line = $"claims={size} people={pool} seed_s={seed.Elapsed.TotalSeconds:F1} read_p50_ms={P(reads, 0.5)} read_p95_ms={P(reads, 0.95)} search_p50_ms={P(searches, 0.5)} search_p95_ms={P(searches, 0.95)}";
            // Written as each size finishes, so a long seed does not lose the smaller results.
            await File.AppendAllTextAsync(Path.Combine(AppContext.BaseDirectory, "memory-claims-perf.txt"), line + "\n");
            Console.WriteLine(line);
        }
    }, null);
}
