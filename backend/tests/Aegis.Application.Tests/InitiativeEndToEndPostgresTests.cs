// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Aegis.Infrastructure;
using Xunit;

namespace Aegis.Application.Tests;

// The initiative from the chat tool to a notice in the conversation, on a disposable PostgreSQL. The real service, worker,
// context reader and memory store run; only the model and the page researcher are fakes.
public sealed class InitiativeEndToEndPostgresTests
{
    private static readonly DateTimeOffset Start = new(2027, 2, 10, 12, 0, 0, TimeSpan.Zero);
    private const string Url = "https://escola.example.test/matricula";
    private const string Notice = "A escola publicou que a matrícula abre em 12 de março, segundo o próprio site oficial.";
    private const string InvalidAnswer = "resposta sem objeto";

    [NodePostgresTests.PostgresFact]
    public Task TheFirstRoundNoticesWithItsSourceAndTheNextDaysReadAnotherSliceAndSilenceIsStored() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(
                Think("Prazo da matrícula", "Qual é o prazo oficial da matrícula do curso técnico de enfermagem?"),
                Judge(notify: true, "deadline_near", Notice),
                Think("Bolsas de estudo", "Quais bolsas de estudo técnico abriram inscrições neste semestre?"),
                Judge(notify: false, "not_relevant"),
                """{"items":[]}""",
                InvalidAnswer);
            var researcher = new PageResearcher();
            var conversationId = await SeedAsync(create);

            // The owner asks in the chat: the tool creates the initiative with its first round due now.
            await using (var db = create())
            {
                var created = await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);
                Assert.Equal(Start, created.NextRunAt);
            }

            // First round: within the minute, one notice in the conversation with its source, the ledger and the position stored.
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
            {
                var notice = await check.ChatMessages.SingleAsync(message => message.Content.Contains(Url));
                Assert.StartsWith(Notice, notice.Content);
                var sentinel = await check.Sentinels.SingleAsync();
                Assert.Equal(Start.AddDays(1), sentinel.NextRunAt);
                using var cursor = JsonDocument.Parse((await check.SentinelSourceStates.SingleAsync(s => s.Kind == "initiative")).Cursor!);
                var entry = Assert.Single(cursor.RootElement.GetProperty("ledger").EnumerateArray());
                Assert.Equal("Prazo da matrícula", entry.GetProperty("subject").GetString());
                Assert.Equal("notified", entry.GetProperty("outcome").GetString());
                Assert.False(string.IsNullOrEmpty(cursor.RootElement.GetProperty("position").GetString()));
                Assert.Single(await check.SentinelDecisions.Where(d => d.Outcome == "round_selected").ToListAsync());
            }

            // Next day: the same subject waits for its review date, so the question is another one, and another memory slice is read.
            clock.Set(Start.AddDays(1));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            var firstMemories = Memories(model.Inputs[0]);
            var secondMemories = Memories(model.Inputs[2]);
            Assert.Contains(secondMemories, line => !firstMemories.Contains(line));
            Assert.Single(researcher.Questions.Where(question => question.Contains("bolsas")));

            // A silent day stores its reason, and an empty answer is a normal silence, not a failure.
            clock.Set(Start.AddDays(2));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
            {
                var reasons = await check.SentinelDecisions.Where(d => d.SourceKind == "initiative" && d.Outcome == "round_silent")
                    .Select(d => d.Reason).ToListAsync();
                Assert.Contains("not_relevant", reasons);
                Assert.Contains("nothing_to_ask", reasons);
            }

            // A technical failure is retried in an hour, not in a day.
            clock.Set(Start.AddDays(3));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
            {
                var sentinel = await check.Sentinels.SingleAsync();
                Assert.Equal(Start.AddDays(3).AddHours(1), sentinel.NextRunAt);
                Assert.Contains(await check.SentinelDecisions.Where(d => d.SourceKind == "initiative").Select(d => d.Reason).ToListAsync(),
                    reason => reason == "model_output_invalid");

                // The owner asks what the initiative has been looking into: subjects, outcome, next round and the current failure.
                var status = await new SentinelService(check, new ReminderInterventionStore(check, clock), [Source(check, clock, model, researcher)], clock)
                    .InitiativeStatusAsync(sentinel.Id, default);
                Assert.NotNull(status);
                Assert.Contains(status!.Recent, line => line.Contains("Prazo da matrícula") && line.Contains("avisou"));
                Assert.Contains(status.Recent, line => line.Contains("Bolsas de estudo") && line.Contains("não avisou, not relevant"));
                Assert.NotNull(status.Problem);
                Assert.Equal(Start.AddDays(3).AddHours(1), status.NextRunAt);
                Assert.True(status.Pool > 200);
            }
        });

    [NodePostgresTests.PostgresFact]
    public Task ThreeFailingDaysTellTheOwnerOnceInTheConversation() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(Enumerable.Repeat(InvalidAnswer, 6).ToArray());
            var researcher = new PageResearcher();
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);
            async Task<int> DayAsync(int day)
            {
                clock.Set(Start.AddDays(day));
                Assert.True(await RoundAsync(create, clock, model, researcher));
                await using var check = create();
                return await check.ChatMessages.CountAsync(message => message.Content.Contains("não conseguiu pesquisar"));
            }
            Assert.Equal(0, await DayAsync(0));
            Assert.Equal(0, await DayAsync(1));
            Assert.Equal(1, await DayAsync(2));
            Assert.Equal(1, await DayAsync(3));
        });

    // The real registrations: the worker finds the initiative among its sources, with every dependency resolvable.
    [Fact]
    public void TheRealRegistrationsProvideTheInitiativeSource()
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:AegisDatabase"] = "Host=unused;Database=unused" };
        using var services = new ServiceCollection().AddLogging().AddApplication()
            .AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(values).Build()).BuildServiceProvider();
        using var scope = services.CreateScope();
        Assert.Contains(scope.ServiceProvider.GetServices<ISentinelSource>(), source => source is InitiativeSource);
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<SentinelProcessor>());
    }

    [NodePostgresTests.PostgresFact]
    public Task AQuestionThatTimesOutKeepsTheNoticeOfTheOtherQuestion() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(TwoThinks("Prazo da matrícula", "Bolsas de estudo"), Judge(notify: true, "deadline_near", Notice));
            var researcher = new PageResearcher { HangAfterFirst = true };
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);

            // The second question never answers: the source ends the round itself, before the worker's own limit.
            Assert.True(await RoundAsync(create, clock, model, researcher, roundLimit: TimeSpan.FromSeconds(5)));
            await using var check = create();
            var notice = await check.ChatMessages.SingleAsync(message => message.Content.Contains(Url));
            Assert.StartsWith(Notice, notice.Content);
            using var cursor = JsonDocument.Parse((await check.SentinelSourceStates.SingleAsync(s => s.Kind == "initiative")).Cursor!);
            var entry = Assert.Single(cursor.RootElement.GetProperty("ledger").EnumerateArray());
            Assert.Equal("Prazo da matrícula", entry.GetProperty("subject").GetString());
            Assert.Equal("notified", entry.GetProperty("outcome").GetString());
        });

    [NodePostgresTests.PostgresFact]
    public Task TheNextDayRoundRunsAfterTwoNoticesAndTheSameDayStaysLimited() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(TwoThinks("Prazo da matrícula", "Bolsas de estudo"), Judge(notify: true, "deadline_near", Notice),
                Judge(notify: true, "grant_open", Notice + " Segunda."), Think("Calendário escolar", "Quais datas do calendário escolar valem neste ano?"),
                Judge(notify: false, "not_relevant"));
            var researcher = new PageResearcher();
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);

            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
                Assert.Equal(2, await check.SentinelDecisions.CountAsync(d => d.SourceKind == "initiative" && d.Outcome == "notified"));

            // Later the same day the limit holds: no question is asked again.
            clock.Set(Start.AddHours(2));
            await SetNextRunAsync(create, Start.AddHours(2));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
                Assert.Contains("daily_limit_reached", await check.SentinelDecisions.Where(d => d.SourceKind == "initiative" && d.Outcome == "round_silent")
                    .Select(d => d.Reason).ToListAsync());

            // The next daily round runs although the two notices were saved minutes after the first claim.
            clock.Set(Start.AddDays(1));
            await SetNextRunAsync(create, Start.AddDays(1));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using var after = create();
            Assert.Contains("not_relevant", await after.SentinelDecisions.Where(d => d.SourceKind == "initiative" && d.Outcome == "round_silent")
                .Select(d => d.Reason).ToListAsync());
        });

    private static string TwoThinks(string first, string second) => JsonSerializer.Serialize(new
    {
        items = new[]
        {
            new { subject = first, publicQuestion = "Qual é o prazo oficial da matrícula do curso técnico de enfermagem?", why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() },
            new { subject = second, publicQuestion = "Quais bolsas de estudo técnico abriram inscrições neste semestre?", why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() },
        }
    });

    private static async Task SetNextRunAsync(Func<AegisDbContext> create, DateTimeOffset nextRun)
    {
        await using var db = create();
        (await db.Sentinels.SingleAsync()).NextRunAt = nextRun;
        await db.SaveChangesAsync();
    }

    private static InitiativeSource Source(AegisDbContext db, TimeProvider clock, IAegisModelClient model, ISentinelTaskResearcher researcher,
        TimeSpan? roundLimit = null) =>
        new(researcher, model, (now, ct) => InitiativeSource.ReadContextAsync(new MemoryStore(db), db, now, ct),
            null, clock, null, null, roundLimit);

    private static async Task<bool> RoundAsync(Func<AegisDbContext> create, TimeProvider clock, ScriptedModel model, PageResearcher researcher,
        TimeSpan? roundLimit = null)
    {
        await using var db = create();
        return await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher, roundLimit)],
            new SentinelEvaluator(model), clock).ProcessNextAsync(default);
    }

    // A conversation and enough old memories that one round cannot read them all: the rotation must move.
    private static async Task<Guid> SeedAsync(Func<AegisDbContext> create)
    {
        await using var db = create();
        var conversation = new Conversation("Chat");
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var claims = new MemoryClaimStore(db);
        var old = Start.AddYears(-3);
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null,
            MemoryTimePrecision.Unknown);
        for (var index = 0; index < 260; index++)
            await claims.CreateClaimAsync(new MemoryRecord($"Memória fictícia {index:D3}: " + new string('x', 180), null, null, old, attributes),
                [], old, default);
        return conversation.Id;
    }

    private static List<string> Memories(string evidence) =>
        JsonDocument.Parse(evidence).RootElement.GetProperty("memories").EnumerateArray()
            .Select(memory => memory.GetProperty("text").GetString() ?? "").ToList();

    private static string Think(string subject, string question) => JsonSerializer.Serialize(new
    {
        items = new[] { new { subject, publicQuestion = question, why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() } }
    });

    private static string Judge(bool notify, string reason, string? text = null) => JsonSerializer.Serialize(new { notify, reason, text });

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Set(DateTimeOffset value) => now = value;
    }

    private sealed class PageResearcher : ISentinelTaskResearcher
    {
        public List<string> Questions { get; } = [];

        // Every question after the first never answers, until the caller cancels it.
        public bool HangAfterFirst { get; init; }

        public async Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            Questions.Add(objective);
            if (HangAfterFirst && Questions.Count > 1) await Task.Delay(Timeout.Infinite, ct);
            var fact = new SentinelTaskFact("matricula-prazo", "inscricoes-abertas", "A escola publicou o calendário da matrícula.",
                [new SentinelEvidenceLink("Escola Oficial", "escola.example.test", Url)]);
            return new SentinelTaskRound(Start, [fact], null);
        }
    }

    // Answers in order, one scripted answer per model call: the thinking step, then the judge.
    private sealed class ScriptedModel(params string[] answers) : IAegisModelClient
    {
        private readonly Queue<string> queue = new(answers);

        // The evidence sent to each call, in order.
        public List<string> Inputs { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Inputs.Add(request.Request.InputItems![1].GetProperty("content").GetString()!);
            var content = queue.Dequeue();
            return Task.FromResult(new ModelToolResponse(content, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
