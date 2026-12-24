// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Diagnostics;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace Aegis.Application.Tests;

// Paid and off by default: the invented conversations of eval/memory/references.json through the real model, the checks and a real database.
// AEGIS_MEMORY_REAL_EVAL=<rounds>, AEGIS_MEMORY_REAL_EVAL_KEY=<Anthropic key>, AEGIS_MEMORY_REAL_EVAL_MODEL, AEGIS_MEMORY_REAL_EVAL_ONLY=<ids>.
public sealed class MemoryReferenceRealModelTests(ITestOutputHelper output)
{
    private sealed record Battery(IReadOnlyList<Person> Entities, IReadOnlyList<Scenario> Scenarios);
    private sealed record Person(string Key, string Name, string Kind, IReadOnlyList<string> Facts);
    private sealed record Turn(string Role, string Text, IReadOnlyList<string> About);
    private sealed record Known(string? About, string Text, string Mode, string? Time);
    private sealed record Expect(string? Mention = null, string? Is = null, bool None = false, bool? Closed = null, bool Revised = false, bool NoNew = false,
        int MinClaims = 0, int MaxClaims = 99, string? Mode = null);
    private sealed record Scenario(string Id, IReadOnlyList<Turn> Turns, string Current, IReadOnlyList<Known> Claims, Expect Expect);

    [Fact]
    public async Task InventedConversationsThroughTheRealModel()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("AEGIS_MEMORY_REAL_EVAL"), out var rounds)) return;
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root!.FullName, "backend", "tests", "eval"))) root = root.Parent;
        var battery = JsonSerializer.Deserialize<Battery>(await File.ReadAllTextAsync(Path.Combine(root.FullName, "backend/tests/eval/memory/references.json")), json)!;
        var only = Environment.GetEnvironmentVariable("AEGIS_MEMORY_REAL_EVAL_ONLY")?.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var http = new Counting(new SocketsHttpHandler());
        var client = new OpenAiMemoryClaimExtractionClient(new HttpClient(), new MemoryAutomaticOptions { MaxOutputTokens = 20000, TimeoutSeconds = 110 }, new AegisMetrics(),
            auxiliary: new AuxiliaryModelClient(new HttpClient(http) { BaseAddress = new("https://api.anthropic.com/"), Timeout = TimeSpan.FromMinutes(3) },
                Options.Create(new AiProviderOptions { DefaultProvider = "anthropic" }),
                Options.Create(new AnthropicOptions
                {
                    ApiKey = Environment.GetEnvironmentVariable("AEGIS_MEMORY_REAL_EVAL_KEY")!,
                    UtilityModel = Environment.GetEnvironmentVariable("AEGIS_MEMORY_REAL_EVAL_MODEL") ?? "claude-haiku-5-5"
                })));
        var good = 0; var total = 0; var readings = 0;
        foreach (var scenario in battery.Scenarios.Where(x => only is not { Length: > 0 } || only.Contains(x.Id)))
            for (var round = 0; round < rounds; round++)
            {
                total++;
                var watch = Stopwatch.StartNew();
                var (problems, lines, second) = await RunAsync(battery, scenario, client);
                if (problems.Count == 0) good++;
                readings += second;
                output.WriteLine($"{(problems.Count == 0 ? "ok  " : "FAIL")} {scenario.Id} {watch.ElapsedMilliseconds} ms {string.Join("; ", problems)}");
                foreach (var line in lines) output.WriteLine("       " + line);
            }
        output.WriteLine($"{good}/{total}; second readings {readings}; {http.Calls} calls; in {http.Input} cached {http.Cached} out {http.Output}; US$ {(http.Input * .1 + http.Cached * .01 + http.Written * .125 + http.Output * .5) / 1e6:F4}");
    }

    private static async Task<(List<string> Problems, List<string> Lines, int Second)> RunAsync(Battery battery, Scenario s, IMemoryClaimExtractionClient client)
    {
        var problems = new List<string>(); var lines = new List<string>(); var second = 0;
        await MemoryReferenceTests.WithWorld(async w =>
        {
            var people = battery.Entities.ToDictionary(x => x.Key, x => w.Entity(x.Name, x.Kind));
            await w.Db.SaveChangesAsync();
            foreach (var person in battery.Entities)
                foreach (var fact in person.Facts) await w.FactAsync(people[person.Key], fact, MemoryReferenceTests.Now.AddDays(-60), "DESCREVE", people.Values.First(x => x.Id != people[person.Key].Id));
            var conversation = new Conversation();
            var turns = s.Turns.Select((t, i) => (Turn: t, Message: conversation.AddMessage(t.Role, t.Text, MemoryReferenceTests.Now.AddMinutes(i - 20)))).ToArray();
            var current = conversation.AddMessage("user", s.Current, MemoryReferenceTests.Now);
            w.Db.Conversations.Add(conversation);
            await w.Db.SaveChangesAsync();
            // What earlier messages were found to be about, as the installation would already have it.
            foreach (var (turn, message) in turns)
                foreach (var key in turn.About) await w.FactAsync(people[key], $"{people[key].CanonicalName} foi assunto da conversa de {message.CreatedAt:HH:mm}.", message.CreatedAt, message: message);
            var before = new List<Guid>();
            foreach (var known in s.Claims)
            {
                var record = new MemoryRecord(known.Text, null, null, MemoryReferenceTests.Now.AddMinutes(-15), new(Enum.Parse<MemoryMode>(known.Mode, true), MemoryCertainty.Firm,
                    MemoryBasis.Stated, null, null, null, known.Time, known.Time is null ? MemoryTimePrecision.Unknown : MemoryTimePrecision.Approximate));
                await w.Claims.CreateClaimAsync(record, [new(record.Id, known.About is null ? null : people[known.About].Id, "sujeito", known.About is null ? "ela" : people[known.About].CanonicalName,
                    null, turns[0].Message.Id, known.About is null ? MemoryParticipantLink.Pending : MemoryParticipantLink.Resolved, MemoryReferenceTests.Now)], MemoryReferenceTests.Now.AddMinutes(-15), default);
                w.Db.MemoryEvidences.Add(new(record.Id, MemorySourceKind.UserStatement, conversation.Id, turns[0].Message.Id, turns[0].Message.CreatedAt, MemoryReferenceTests.Now));
                before.Add(record.Id);
            }
            await w.Db.SaveChangesAsync();
            var source = new MemoryExtractionSource(conversation.Id, current.Id, current.Content, current.CreatedAt, turns.Select(x => new MemoryRecentMessage(x.Turn.Role, x.Turn.Text, x.Message.Id)).ToArray());
            var input = (await w.Ingestion.BuildInputAsync(source, default))!;
            var output = await client.ExtractAsync(input, default);
            var review = await w.Ingestion.ReviewAsync(client, input, output, default);
            second = review.Verdicts.Count > 0 ? 1 : 0;
            var summary = await w.Ingestion.ApplyAsync(source, input, output, default, review);

            var learned = await w.Db.MemoryRecords.AsNoTracking().Where(r => r.Status == MemoryStatus.Active && w.Db.MemoryEvidences.Any(e => e.MemoryId == r.Id && e.SourceMessageId == current.Id)).ToArrayAsync();
            var ids = learned.Select(x => x.Id).ToArray();
            var links = await w.Db.MemoryParticipants.AsNoTracking().Where(p => ids.Contains(p.ClaimId)).ToArrayAsync();
            var names = people.ToDictionary(x => x.Value.Id, x => x.Key);
            foreach (var claim in learned)
                lines.Add($"[{claim.Mode}{(claim.TimeText is null ? "" : " t=" + claim.TimeText)}] {claim.Content} {{{string.Join("; ", links.Where(p => p.ClaimId == claim.Id && p.Mention is not null)
                    .Select(p => $"{p.Mention}={(p.EntityId is { } id ? names.GetValueOrDefault(id, "outro") : "?")}/{p.Link}"))}}}");
            if (summary.Skipped > 0) lines.Add("skipped " + string.Join(",", summary.SkipReasons!.Select(x => x.Key + "=" + x.Value)));
            if (s.Expect.None && learned.Length > 0) problems.Add("learned from a complaint");
            if (!s.Expect.None && learned.Length == 0) problems.Add("nothing learned");
            if (learned.Length > 0 && (learned.Length < s.Expect.MinClaims || learned.Length > s.Expect.MaxClaims)) problems.Add($"{learned.Length} claims");
            if (s.Expect.Mode is { } mode && learned.Any(x => !string.Equals(x.Mode.ToString(), mode, StringComparison.OrdinalIgnoreCase))) problems.Add("wrong mode");
            if (s.Expect.NoNew && learned.Any(x => x.LineageId is null ? !before.Contains(x.Id) : false)) problems.Add("repeated as new");
            if (s.Expect.Mention is { } mention)
            {
                var wanted = MemoryText.Normalize(mention, 200);
                var said = links.Where(p => p.NormalizedMention is { } m && (m == wanted || m.EndsWith(" " + wanted) || wanted.EndsWith(" " + m))).ToArray();
                var expected = s.Expect.Is is null ? (Guid?)null : people[s.Expect.Is].Id;
                if (said.Any(p => p.EntityId is not null && p.EntityId != expected && p.Link == MemoryParticipantLink.Resolved)) problems.Add("WRONG PERSON");
                if (expected is not null && !links.Any(p => p.EntityId == expected && p.Link == MemoryParticipantLink.Resolved)) problems.Add("left open");
                // The sentence never names someone who is not tied to it.
                foreach (var claim in learned)
                    foreach (var person in people.Values.Where(x => x.EntityType == people.GetValueOrDefault(s.Expect.Is ?? "")?.EntityType || s.Expect.Is is null))
                        if (claim.Content.Contains(person.CanonicalName, StringComparison.OrdinalIgnoreCase) && !s.Current.Contains(person.CanonicalName, StringComparison.OrdinalIgnoreCase) &&
                            !links.Any(p => p.ClaimId == claim.Id && p.EntityId == person.Id)) problems.Add($"names {person.CanonicalName} without a link");
            }
            if (s.Expect.Closed is { } closed)
            {
                var ended = await w.Db.MemoryClaimLinks.AnyAsync(l => before.Contains(l.TargetClaimId) && (l.Effect == MemoryClaimEffect.Realizes || l.Effect == MemoryClaimEffect.RealizesOtherWay ||
                    l.Effect == MemoryClaimEffect.Replaces || l.Effect == MemoryClaimEffect.Abandons));
                if (ended != closed) problems.Add(ended ? "plan closed without reason" : "plan left open");
            }
            if (s.Expect.Revised && !await w.Db.MemoryRecords.AnyAsync(x => before.Contains(x.Id) && x.Status == MemoryStatus.Superseded)) problems.Add("plan not revised");
        }, seedPeople: false);
        return (problems.Distinct().ToList(), lines, second);
    }

    private sealed class Counting(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public int Calls; public long Input, Cached, Written, Output;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            for (var attempt = 0; ; attempt++)
            {
                var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(ct);
                using var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = body is null ? null : new ByteArrayContent(body) };
                foreach (var header in request.Headers) copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
                copy.Content?.Headers.TryAddWithoutValidation("Content-Type", "application/json");
                var response = await base.SendAsync(copy, ct);
                if ((int)response.StatusCode is 429 or >= 500 && attempt < 3) { await Task.Delay(3000 * (attempt + 1), ct); continue; }
                var text = await response.Content.ReadAsStringAsync(ct);
                response.Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json");
                if (response.IsSuccessStatusCode && JsonDocument.Parse(text).RootElement.TryGetProperty("usage", out var u))
                {
                    long N(string k) => u.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                    Calls++; Input += N("input_tokens"); Cached += N("cache_read_input_tokens"); Written += N("cache_creation_input_tokens"); Output += N("output_tokens");
                }
                return response;
            }
        }
    }
}
