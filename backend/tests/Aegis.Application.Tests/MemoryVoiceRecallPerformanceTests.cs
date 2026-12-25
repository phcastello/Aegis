// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Opt-in measurement (AEGIS_MEMORY_VOICE_PERF=1) of hands-free local recall, forget reach and the remember lookup.
// Invented names only, on a disposable database. Writes the summary next to the test binaries.
public sealed class MemoryVoiceRecallPerformanceTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] First = ["Clara", "Beto", "Lia", "Tomé", "Iago", "Nina", "Rui", "Dora", "Felipe", "Helena", "Otávio", "Marta", "Caio", "Bia", "Leo", "Teresa", "Vitor", "Julia", "Gil", "Rita", "Heitor", "Sara", "Davi", "Elisa", "Bruno", "Irene", "Lucas", "Olga", "Hugo", "Vera"];
    private static readonly string[] Last = ["Bastos", "Ramos", "Mendes", "Costa", "Lemos", "Prado", "Freitas", "Abreu", "Nunes", "Vieira", "Castro", "Moura", "Pires", "Dantas", "Leal", "Matos", "Sales", "Teixeira", "Brito", "Faria", "Lopes", "Melo", "Porto", "Rocha", "Torres", "Viana", "Assis", "Couto", "Garcia", "Reis"];

    [NodePostgresTests.PostgresFact]
    public Task VoiceRecallRememberAndForgetCostsOnDisposableDatabase() => NodePostgresTests.WithDatabase(async create =>
    {
        if (Environment.GetEnvironmentVariable("AEGIS_MEMORY_VOICE_PERF") != "1") return;
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var counter = new QueryCounter();
        using var subscription = DiagnosticListener.AllListeners.Subscribe(counter);

        // 829 people with unique names, 25 homonyms (same name, other type), "Mar" and "Lua" as common words, ~120 aliases.
        var entities = new List<MemoryEntity>();
        for (var i = 0; i < 829; i++)
            entities.Add(new MemoryEntity(First[i % 30] + " " + Last[(7 * (i % 30) + i / 30) % 30], "pessoa", Base));
        for (var j = 0; j < 25; j++) entities.Add(new MemoryEntity(entities[j].CanonicalName, "lugar", Base));
        entities.Add(new MemoryEntity("Mar", "pessoa", Base));
        entities.Add(new MemoryEntity("Lua", "pessoa", Base));
        db.MemoryEntities.AddRange(entities);
        await db.SaveChangesAsync();
        for (var i = 0; i < 829; i += 7) db.MemoryEntityAliases.Add(new MemoryEntityAlias(entities[i].Id, "Apelido " + i, Base));
        await db.SaveChangesAsync();

        // 1,500 claims, about 2.7 participants each.
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        var seed = Stopwatch.StartNew();
        for (var i = 0; i < 1500; i++)
        {
            var people = new List<MemoryEntity> { entities[(i * 7) % 829], entities[(i * 13 + 5) % 829] };
            if (i % 2 == 0) people.Add(entities[(i * 3 + 1) % 829]);
            if (i % 5 == 0) people.Add(entities[(i * 11 + 2) % 829]);
            if (i % 100 == 0) people.Add(entities[854]);
            people = people.DistinctBy(p => p.Id).ToList();
            var text = $"{people[0].CanonicalName} fez a atividade {i} com {people[1].CanonicalName}";
            var claim = new MemoryRecord(text, null, null, Base.AddMinutes(i), attributes);
            await store.CreateClaimAsync(claim, people.Select(p => new MemoryParticipant(claim.Id, p.Id, "pessoa", p.CanonicalName,
                null, null, MemoryParticipantLink.Resolved, Base.AddMinutes(i))).ToArray(), Base.AddMinutes(i), CancellationToken.None);
        }
        seed.Stop();
        var participants = await db.MemoryParticipants.CountAsync();

        // Uncapped local deadline: the real cost is measured, and the 250 ms drop is counted from the elapsed time.
        var retriever = new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions { LocalRecallTimeoutMs = 60_000 }, TimeProvider.System);
        (string Text, string[] Recent)[] sentences =
        [
            ("Falei com a Clara Bastos ontem", []),
            ("Clara Bastos disse que vem", []),
            ("Ninguém aqui conhece esse assunto", []),
            ("Mar está bonito hoje", []),
            ("e ela, quando volta?", ["Falei com a Lia Leal ontem"]),
            ("Apelido 14 já chegou", []),
            ("Lua apareceu no fim da tarde", []),
        ];

        var ids = new StringBuilder();
        async Task<(double Ms, int Queries, bool Dropped)> Call(int k)
        {
            var (text, recent) = sentences[k % sentences.Length];
            counter.Count = 0;
            var t = Stopwatch.StartNew();
            var result = await retriever.BuildAutomaticContextResultAsync(text, recent, CancellationToken.None, localOnly: true);
            var ms = t.Elapsed.TotalMilliseconds;
            ids.Append(string.Join(",", result.MemoryIds)).Append(';');
            return (ms, counter.Count, ms > 250);
        }

        var first = await Call(0);
        for (var k = 0; k < 20; k++) await Call(k);
        ids.Clear();
        var voice = new List<double>();
        var queries = new List<double>();
        var bySentence = sentences.Select(_ => new List<double>()).ToArray();
        var dropped = 0;
        for (var k = 0; k < 200; k++)
        {
            var (ms, q, d) = await Call(k);
            voice.Add(ms); queries.Add(q); bySentence[k % sentences.Length].Add(ms); if (d) dropped++;
        }
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids.ToString())));

        var forget = new List<double>();
        var remember = new List<double>();
        var names200 = new List<double>();
        for (var k = 0; k < 200; k++)
        {
            var t = Stopwatch.StartNew();
            await new MemoryStore(db).ListEntityNamesAsync(CancellationToken.None);
            names200.Add(t.Elapsed.TotalMilliseconds);
        }
        for (var k = 0; k < 20; k++)
        {
            var t = Stopwatch.StartNew();
            await new MemoryClaimStore(db).MeasureForgetReachAsync(entities[(k * 37) % 829].Id, CancellationToken.None);
            forget.Add(t.Elapsed.TotalMilliseconds);
            t.Restart();
            var names = await new MemoryStore(db).ListEntityNamesAsync(CancellationToken.None);
            MemoryClaimRetriever.UnambiguousMentions(names, "Falei com a Clara Bastos ontem");
            remember.Add(t.Elapsed.TotalMilliseconds);
        }

        static string P(List<double> xs, double q) { var s = xs.Order().ToList(); return s[Math.Min(s.Count - 1, (int)Math.Ceiling(q * s.Count) - 1)].ToString("F1", System.Globalization.CultureInfo.InvariantCulture); }
        var perSentence = string.Join(" ", bySentence.Select((xs, i) => $"s{i}_p50={P(xs, 0.5)}"));
        var line = $"names_p50_ms={P(names200, 0.5)} names_p95_ms={P(names200, 0.95)} {perSentence} participants={participants} people={entities.Count} seed_s={seed.Elapsed.TotalSeconds:F1} first_call_ms={first.Ms:F1} first_queries={first.Queries} " +
            $"voice_p50_ms={P(voice, 0.5)} voice_p95_ms={P(voice, 0.95)} voice_max_ms={P(voice, 1)} queries_per_call={P(queries, 0.5)} dropped_at_250={dropped}/200 " +
            $"forget_p50_ms={P(forget, 0.5)} forget_max_ms={P(forget, 1)} remember_lookup_p50_ms={P(remember, 0.5)} remember_lookup_max_ms={P(remember, 1)} ids_digest={digest[..16]}";
        await File.AppendAllTextAsync(Path.Combine(AppContext.BaseDirectory, "memory-voice-perf.txt"), line + "\n");
        Console.WriteLine(line);
        Assert.True(first.Queries > 0);
    }, null);

    // Counts every EF Core command executed while measuring; global, so the test only reads it around one call.
    private sealed class QueryCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        public int Count;
        public void OnNext(DiagnosticListener listener) { if (listener.Name == "Microsoft.EntityFrameworkCore") listener.Subscribe(this); }
        public void OnNext(KeyValuePair<string, object?> e) { if (e.Key == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting") Interlocked.Increment(ref Count); }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }
}
