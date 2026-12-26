// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Sentinels;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

// Scheduled tasks reuse the Sentinel source framework. Every test here uses fakes: no model, no web, no site.
public sealed class ScheduledTaskSourceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private const string Objective = "Acompanhe o andamento do Six Invitational 2027 e me avise do que for importante.";

    [Fact]
    public async Task ResearchUsesTheChatPathWithNativeSearchAndOnlyThePageReader()
    {
        var model = new FixtureModel(Output(Fact("six-invitational", "calendar", "O calendário foi publicado.", "https://six.example.test/calendario")),
            Reached("https://six.example.test/calendario"));
        var round = await Researcher(model).ResearchAsync(Objective, [], 3, default);

        Assert.Equal("six-invitational", Assert.Single(round.Facts).FactKey);
        Assert.Equal("https://six.example.test/calendario", Assert.Single(Assert.Single(round.Facts).Links).Url);
        var request = Assert.IsType<ModelToolRequest>(model.Request);
        Assert.Equal(new[] { "read_public_page" }, request.Tools.Select(tool => tool.Name));
        Assert.Equal(new WebSearchOptions().MaxSearchActionsPerTurn, request.NativeSearchActionBudget);
    }

    [Fact]
    public async Task LinksTheModelInventsAreDroppedFromFactsAndLoginOffers()
    {
        var fact = Output(Fact("ubisoft-tickets", "sale", "Os ingressos entraram à venda.", "https://ubisoft-tickets.example.test/venda"));
        var invented = await Researcher(new FixtureModel(fact, Reached("https://six.example.test/calendario")))
            .ResearchAsync(Objective, [], 3, default);
        Assert.Empty(invented.Facts);

        var login = """{"facts":[],"loginHelp":{"site":"example.test","url":"https://example.test/conta","text":"O site pede conta. Como você quer que eu trate isso?"}}""";
        var offer = await Researcher(new FixtureModel(login, Reached("https://six.example.test/calendario")))
            .ResearchAsync(Objective, [], 3, default);
        Assert.Null(offer.LoginHelp);
    }

    // Story: the model named the source "Feira (página de avisos)" and a fact read on the page was thrown away with the name.
    [Fact]
    public async Task ASourceNameThatCannotBeShownGivesWayToTheSiteAndKeepsTheFact()
    {
        const string url = "https://six.example.test/calendario";
        var output = $$"""{"facts":[{"factKey":"six-invitational","materialKey":"calendar","text":"O calendário foi publicado.","sources":[{"publisher":"Six (página do calendário)","url":"{{url}}"}]}],"loginHelp":null}""";
        var round = await Researcher(new FixtureModel(output, Reached(url))).ResearchAsync(Objective, [], 3, default);

        Assert.Equal(0, round.RejectedFacts);
        var link = Assert.Single(Assert.Single(round.Facts).Links);
        Assert.Equal(("six.example.test", url), (link.Publisher, link.Url));
    }

    [Fact]
    public async Task InvalidStructuredOutputRecordsAReasonAndNotifiesNothing()
    {
        var batch = await Source(Researcher(new FixtureModel("não é JSON"))).ReadAsync("task:v1", null, Context(), default);

        Assert.Empty(batch.Observations);
        Assert.Equal("model_output_invalid", batch.Round);
    }

    [Fact]
    public async Task AFactAfterOneSentenceOfProseIsKeptWhetherFencedOrBare()
    {
        var json = Output(Fact("six-invitational", "calendar", "O calendário foi publicado.", "https://six.example.test/calendario"));
        var prose = "Encontrei o calendário na página oficial.\n";
        var fenced = await Researcher(new FixtureModel(prose + "```json\n" + json + "\n```", Reached("https://six.example.test/calendario")))
            .ResearchAsync(Objective, [], 3, default);
        var bare = await Researcher(new FixtureModel(prose + json, Reached("https://six.example.test/calendario")))
            .ResearchAsync(Objective, [], 3, default);

        Assert.Equal("six-invitational", Assert.Single(fenced.Facts).FactKey);
        Assert.Equal("six-invitational", Assert.Single(bare.Facts).FactKey);

        // A fact after prose still needs a page the round really reached.
        var unreached = await Researcher(new FixtureModel(prose + json, Reached("https://six.example.test/outra")))
            .ResearchAsync(Objective, [], 3, default);
        Assert.Empty(unreached.Facts);
    }

    [Fact]
    public async Task ProseWithoutAnObjectAndTwoObjectsOrTrailingTextAreRejected()
    {
        var json = Output(Fact("six-invitational", "calendar", "O calendário foi publicado.", "https://six.example.test/calendario"));
        var reached = Reached("https://six.example.test/calendario");

        await Assert.ThrowsAsync<SentinelSourceException>(() =>
            Researcher(new FixtureModel("Não encontrei nada novo nesta página.", reached)).ResearchAsync(Objective, [], 3, default));
        await Assert.ThrowsAsync<SentinelSourceException>(() =>
            Researcher(new FixtureModel(json + "\n" + json, reached)).ResearchAsync(Objective, [], 3, default));
        await Assert.ThrowsAsync<SentinelSourceException>(() =>
            Researcher(new FixtureModel(json + "\nEspero ter ajudado.", reached)).ResearchAsync(Objective, [], 3, default));
    }

    [Fact]
    public async Task FactsWithoutHttpsSourcesAreDroppedAndTheRoundSaysFactsRejected()
    {
        var raw = Output(Fact("six-invitational", "calendar", "O calendário foi publicado.", "http://six.example.test/calendario"));
        var batch = await Source(Researcher(new FixtureModel(raw))).ReadAsync("task:v1", null, Context(), default);

        Assert.Empty(batch.Observations);
        Assert.Equal("facts_rejected", batch.Round);
    }

    [Fact]
    public async Task FactsWithBadKeysAreRejectedNotCalledNothingNew()
    {
        var raw = Output(Fact("Seis Oficial!", "calendar", "O calendário foi publicado.", "https://six.example.test/calendario"));
        var batch = await Source(Researcher(new FixtureModel(raw))).ReadAsync("task:v1", null, Context(), default);

        Assert.Empty(batch.Observations);
        Assert.Equal("facts_rejected", batch.Round);
    }

    [Fact]
    public async Task ThreeNewFactsOfOneRoundAreOneNoticeCoveringAllThree()
    {
        var research = new FakeResearcher();
        research.Rounds.Enqueue(Round(
            Fact("six-invitational", "calendar", "O calendário foi publicado.", "https://six.example.test/calendario"),
            Fact("six-venues", "venues", "Os locais foram anunciados.", "https://six.example.test/locais"),
            Fact("six-tickets", "sale", "Os ingressos entraram à venda.", "https://six.example.test/ingressos")));
        var batch = await Source(research).ReadAsync("task:v1", null, Context(), default);

        var notice = Assert.Single(batch.Observations);
        Assert.Contains("O calendário foi publicado.", notice.Text);
        Assert.Contains("Os locais foram anunciados.", notice.Text);
        Assert.Contains("Os ingressos entraram à venda.", notice.Text);
        Assert.Equal(3, notice.ConfirmedFact!.Links.Count);
        Assert.Equal(2, notice.JoinedFacts!.Count);
        Assert.Equal(TaskSource.FactsSelected, batch.Round);
    }

    [Fact]
    public async Task ARoundWhereOneFactWasToldBeforeMakesOneNoticeWithTheTwoNewOnes()
    {
        var research = new FakeResearcher();
        research.Rounds.Enqueue(Round(
            Fact("six-invitational", "calendar", "O calendário foi publicado.", "https://six.example.test/calendario"),
            Fact("six-venues", "venues", "Os locais foram anunciados.", "https://six.example.test/locais"),
            Fact("six-tickets", "sale", "Os ingressos entraram à venda.", "https://six.example.test/ingressos")));
        var recent = new[] { new SentinelKnownFact("six-invitational", "calendar", "https://six.example.test/calendario", Now.AddDays(-1)) };
        var batch = await Source(research).ReadAsync("task:v1", null, Context(recent), default);

        var notice = Assert.Single(batch.Observations);
        Assert.DoesNotContain("O calendário foi publicado.", notice.Text);
        Assert.Contains("Os locais foram anunciados.", notice.Text);
        Assert.Contains("Os ingressos entraram à venda.", notice.Text);
        Assert.Equal("venues", notice.ConfirmedFact!.MaterialKey);
        Assert.Equal("sale", Assert.Single(notice.JoinedFacts!).MaterialKey);
    }

    [Fact]
    public async Task ARepeatedFactIsSilentAndAChangedStateIsStillTold()
    {
        var research = new FakeResearcher();
        var source = Source(research);
        var recent = new[] { new SentinelKnownFact("six-invitational", "calendar", "https://six.example.test/calendario", Now.AddDays(-1)) };

        research.Rounds.Enqueue(Round(Fact("six-invitational", "calendar", "O calendário foi publicado.")));
        var repeated = await source.ReadAsync("task:v1", null, Context(recent), default);
        Assert.Empty(repeated.Observations);
        Assert.Equal("all_duplicates", repeated.Round);

        research.Rounds.Enqueue(Round(Fact("six-invitational", "venues", "Os locais foram anunciados.")));
        var changed = await source.ReadAsync("task:v1", null, Context(recent), default);
        Assert.Equal("venues", Assert.Single(changed.Observations).ConfirmedFact!.MaterialKey);
        Assert.Equal(TaskSource.FactsSelected, changed.Round);
    }

    [Fact]
    public async Task ASilentRoundRecordsItsReason()
    {
        var batch = await Source(new FakeResearcher()).ReadAsync("task:v1", null, Context(), default);

        Assert.Empty(batch.Observations);
        Assert.Equal("nothing_new", batch.Round);
    }

    [Fact]
    public async Task TheLoginOfferIsMadeOncePerSite()
    {
        var research = new FakeResearcher();
        var source = Source(research);
        var offer = new SentinelTaskFact("login-example-test", "login_help",
            "O site pede conta para mostrar a tabela. Como você quer que eu trate isso?", [new("Example", "example.test", "https://example.test/tabela")]);

        research.Rounds.Enqueue(new(Now, [], offer));
        var first = await source.ReadAsync("task:v1", null, Context(), default);
        Assert.Equal("login-example-test", Assert.Single(first.Observations).ThreadKey);

        research.Rounds.Enqueue(new(Now, [], offer));
        var known = new[] { new SentinelKnownFact("login-example-test", "login_help", "https://example.test/tabela", Now) };
        var second = await source.ReadAsync("task:v1", null, Context(known), default);
        Assert.Empty(second.Observations);
        Assert.Equal("all_duplicates", second.Round);
    }

    [Fact]
    public async Task NoResearchHappensWhenTheDailyLimitLeavesNoNotice()
    {
        var research = new FakeResearcher();
        var batch = await Source(research).ReadAsync("task:v1", null, new SentinelSourceContext(Objective, [], 0), default);

        Assert.Equal("daily_limit_reached", batch.Round);
        Assert.Empty(research.Calls);
    }

    [Fact]
    public async Task TheRoundAsksForNoMoreFactsThanTheRemainingLimit()
    {
        var research = new FakeResearcher();
        await Source(research).ReadAsync("task:v1", null, new SentinelSourceContext(Objective, [], 2), default);

        Assert.Equal(2, Assert.Single(research.Calls).Maximum);
    }

    [Fact]
    public void TheSourceKindIsTask()
    {
        Assert.Equal("task", new TaskSource(new FakeResearcher()).Kind);
    }

    private static SentinelSourceContext Context(IReadOnlyList<SentinelKnownFact>? recent = null) =>
        new(Objective, recent ?? [], int.MaxValue);

    private static TaskSource Source(ISentinelTaskResearcher researcher) => new(researcher, NullLogger<TaskSource>.Instance);

    // Story: the owner's sentence about a notice names someone. The own-initiative research goes to a public search and must not carry it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAResearchThatAsksForThemReceivesTheOwnersLessons(bool withLessons)
    {
        var model = new FixtureModel("""{"facts":[],"loginHelp":null}""");
        var researcher = new SentinelTaskResearcher(model, new NoPages(), new WebSearchOptions(), new AegisMetrics(),
            NullLogger<AegisToolLoop>.Instance, TimeProvider.System, new OneLesson("Não me avise mais disso, a Noêmia já foi contratada."));

        await researcher.ResearchAsync("Qual é o prazo da inscrição?", [], 3, default, withLessons);

        var sent = System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize(model.Request));
        Assert.Equal(withLessons, sent.Contains("contratada"));
    }

    private sealed class OneLesson(string text) : INoticeLessons
    {
        public Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NoticeLesson>>([new(Guid.NewGuid(), text, "task", Now)]);
        public Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId,
            bool suppressExtraction, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RemoveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }

    private static SentinelTaskResearcher Researcher(FixtureModel model) =>
        new(model, new NoPages(), new WebSearchOptions(), new AegisMetrics(), NullLogger<AegisToolLoop>.Instance, TimeProvider.System);

    private static SentinelTaskFact Fact(string factKey, string materialKey, string text, string url = "https://six.example.test/calendario") =>
        new(factKey, materialKey, text, [new("Six Oficial", "six.example.test", url)]);

    private static SentinelTaskRound Round(params SentinelTaskFact[] facts) => new(Now, facts, null);

    // Provider evidence for the pages the round really reached, as the tool loop records them.
    private static string Reached(params string[] urls) => JsonSerializer.Serialize(new
    {
        webResearch = new { sources = urls.Select(url => new { url, title = (string?)null, kind = "opened", cited = false }) }
    });

    // The model output carries publisher and url, as the researcher's prompt asks.
    private static string Output(SentinelTaskFact fact) => JsonSerializer.Serialize(new
    {
        facts = new[] { new { factKey = fact.FactKey, materialKey = fact.MaterialKey, text = fact.Text,
            sources = fact.Links.Select(link => new { publisher = link.Publisher, url = link.Url }) } },
        loginHelp = (object?)null
    });

    private sealed class FakeResearcher : ISentinelTaskResearcher
    {
        public Queue<SentinelTaskRound> Rounds { get; } = new();
        public List<(string Objective, IReadOnlyList<SentinelKnownFact> Recent, int Maximum)> Calls { get; } = [];

        public Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            Calls.Add((objective, recent, maximum));
            return Task.FromResult(Rounds.Count > 0 ? Rounds.Dequeue() : new SentinelTaskRound(Now, [], null));
        }
    }

    private sealed class NoPages : IPublicPageReader
    {
        public Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FixtureModel(string content, string? metadata = null) : IAegisModelClient
    {
        public ModelToolRequest? Request { get; private set; }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ModelToolResponse(content, "fixture", "fixture", ModelPurpose.Chat, [], [], null, metadata,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}

public sealed class ScheduledTaskToolTests
{
    private static readonly ToolExecutionContext Context = new(Guid.NewGuid(), Guid.NewGuid(),
        "Acompanhe o Six Invitational 2027 e me avise do que for importante.");

    [Fact]
    public async Task CreateAcceptsAWeeklyTaskWithAnOptionalLimitAndNoWarning()
    {
        var service = new TaskService();
        var result = await Create(service, new { objective = Context.UserContent, sources = new[] { "task" }, intervalMinutes = 10080, maxNoticesPerDay = 3 });

        Assert.True(result.Success);
        Assert.Equal(10080, service.RequestedCadence);
        Assert.Equal(3, service.RequestedLimit);
        Assert.Empty(Warnings(result));
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public async Task MoreThanTenActiveTasksAddsANoteButDoesNotRefuse(int existing, bool noted)
    {
        var service = new TaskService { Existing = Enumerable.Range(0, existing).Select(_ => TaskService.View(Guid.NewGuid(), 1440, null)).ToList() };
        var result = await Create(service, new { objective = Context.UserContent, sources = new[] { "task" } });

        Assert.True(result.Success);
        Assert.Equal(noted, Warnings(result).Any(note => note.Contains("tarefas programadas ativas")));
    }

    [Fact]
    public async Task AnIntervalShorterThanAnHourAddsANoteButIsAccepted()
    {
        var service = new TaskService();
        var result = await Create(service, new { objective = Context.UserContent, sources = new[] { "task" }, intervalMinutes = 30 });

        Assert.True(result.Success);
        Assert.Equal(30, service.RequestedCadence);
        Assert.Contains(Warnings(result), note => note.Contains("a cada 30 minutos"));
    }

    [Theory]
    [InlineData("paused", false)]
    [InlineData("active", true)]
    public async Task AShortIntervalNoteOnlyAppearsWhileTheTaskIsActive(string state, bool noted)
    {
        // The create tool remembers the task in this conversation, so the update may name it.
        var refs = new SentinelToolReferences(TimeProvider.System);
        var service = new TaskService { UpdateInterval = 5 };
        var created = await new SentinelCreateTool(service, refs).ExecuteAsync(
            JsonSerializer.SerializeToElement(new { objective = Context.UserContent, sources = new[] { "task" }, intervalMinutes = 5 }), Context);
        var id = JsonDocument.Parse(created.Content).RootElement.GetProperty("sentinel").GetProperty("id").GetGuid();
        var result = await new SentinelUpdateTool(service, refs)
            .ExecuteAsync(JsonSerializer.SerializeToElement(new { sentinelId = id, state }), Context);

        Assert.True(result.Success);
        Assert.Equal(noted, Warnings(result).Any(note => note.Contains("a cada 5 minutos")));
    }

    [Theory]
    [InlineData(720, false)]
    [InlineData(288, false)]
    [InlineData(240, true)]
    public async Task AnInitiativeAskedForMoreThanFiveLooksADayGetsANoteSayingSo(int interval, bool noted)
    {
        var refs = new SentinelToolReferences(TimeProvider.System);
        var service = new TaskService { UpdateInterval = interval, UpdateSources = ["initiative"] };
        var created = await new SentinelCreateTool(service, refs).ExecuteAsync(
            JsonSerializer.SerializeToElement(new { objective = Context.UserContent, sources = new[] { "task" }, intervalMinutes = 5 }), Context);
        var id = JsonDocument.Parse(created.Content).RootElement.GetProperty("sentinel").GetProperty("id").GetGuid();
        var result = await new SentinelUpdateTool(service, refs)
            .ExecuteAsync(JsonSerializer.SerializeToElement(new { sentinelId = id, intervalMinutes = interval }), Context);

        Assert.True(result.Success);
        Assert.Equal(noted, Warnings(result).Any(note => note.Contains("no máximo 5 vezes por dia")));
    }

    [Fact]
    public void SchemasOfferTheTaskSourceAndTheOptionalLimit()
    {
        var refs = new SentinelToolReferences(TimeProvider.System);
        var create = new SentinelCreateTool(new TaskService(), refs).ParametersSchema.GetProperty("properties");
        var update = new SentinelUpdateTool(new TaskService(), refs).ParametersSchema.GetProperty("properties");

        Assert.Contains("task", create.GetProperty("sources").GetProperty("items").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(44640, create.GetProperty("intervalMinutes").GetProperty("maximum").GetInt32());
        Assert.True(create.TryGetProperty("maxNoticesPerDay", out _));
        Assert.True(update.TryGetProperty("maxNoticesPerDay", out _));
        Assert.True(update.TryGetProperty("clearNoticeLimit", out _));
    }

    private static Task<AegisToolResult> Create(TaskService service, object args) =>
        new SentinelCreateTool(service, new SentinelToolReferences(TimeProvider.System))
            .ExecuteAsync(JsonSerializer.SerializeToElement(args), Context);

    private static string[] Warnings(AegisToolResult result) =>
        JsonDocument.Parse(result.Content).RootElement.GetProperty("warnings").EnumerateArray().Select(note => note.GetString()!).ToArray();

    private sealed class TaskService : ISentinelService
    {
        public List<SentinelView> Existing { get; set; } = [];
        public int? RequestedCadence { get; private set; }
        public int? RequestedLimit { get; private set; }

        public static SentinelView View(Guid id, int interval, int? limit) =>
            new(id, "Acompanhe", ["task"], interval, "active", DateTimeOffset.UnixEpoch, null, MaxNoticesPerDay: limit);

        public Task<SentinelView> CreateAsync(Guid conversationId, string objective, IReadOnlyList<string> sources,
            int? intervalMinutes, CancellationToken ct, DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null)
        {
            RequestedCadence = intervalMinutes;
            RequestedLimit = maxNoticesPerDay;
            return Task.FromResult(View(Guid.NewGuid(), intervalMinutes ?? SentinelTasks.DefaultIntervalMinutes, maxNoticesPerDay));
        }

        public Task<IReadOnlyList<SentinelView>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SentinelView>>(Existing.Append(View(Guid.NewGuid(), 1440, null)).ToArray());

        public Task<SentinelView> EnableGeneralGmailAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<SentinelView> EnableTechnologyNewsAsync(string? interests, CancellationToken ct) => throw new NotSupportedException();
        public int UpdateInterval { get; set; } = 1440;
        public string[] UpdateSources { get; set; } = ["task"];

        public Task<SentinelView> UpdateAsync(Guid id, string? objective, IReadOnlyList<string>? sources, int? intervalMinutes,
            string? state, CancellationToken ct, DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null, bool clearNoticeLimit = false) =>
            Task.FromResult(new SentinelView(id, "Acompanhe", UpdateSources, UpdateInterval, state ?? "active", DateTimeOffset.UnixEpoch, null));
        public Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(Guid id, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<SentinelHistoryItem> AcknowledgeAsync(Guid id, Guid decisionId, CancellationToken ct) => throw new NotSupportedException();
    }
}

// The in-memory fixture runs the real service, worker and task source together.
public sealed class ScheduledTaskEngineTests
{
    private const string Objective = "Acompanhe o Six Invitational 2027 e me avise do que for importante.";

    [Fact]
    public async Task WeeklyIntervalsAreAcceptedForTasksButNotForEmail()
    {
        await using var f = new Fixture();
        var conversation = await f.NewConversation();
        var task = await f.Service.CreateAsync(conversation, Objective, ["task"], 10080, default);
        Assert.Equal(10080, task.IntervalMinutes);

        var tooLong = await Assert.ThrowsAsync<SentinelException>(() => f.Service.CreateAsync(conversation, Objective, ["task"], 44641, default));
        Assert.Equal("sentinel_invalid_interval", tooLong.Code);
        var email = await Assert.ThrowsAsync<SentinelException>(() => f.Service.CreateAsync(conversation, "Acompanhe e-mails.", ["gmail"], 10080, default));
        Assert.Equal("sentinel_invalid_interval", email.Code);
        var limitOnEmail = await Assert.ThrowsAsync<SentinelException>(() =>
            f.Service.CreateAsync(conversation, "Acompanhe e-mails.", ["gmail"], 60, default, maxNoticesPerDay: 2));
        Assert.Equal("sentinel_invalid_notice_limit", limitOnEmail.Code);
    }

    [Fact]
    public async Task ATaskCannotShareASentinelWithAnotherSourceSoItsLongIntervalDoesNotReachEmail()
    {
        await using var f = new Fixture();
        var conversation = await f.NewConversation();
        var mixed = await Assert.ThrowsAsync<SentinelException>(() =>
            f.Service.CreateAsync(conversation, Objective, ["gmail", "task"], 44640, default));
        Assert.Equal("sentinel_invalid_source", mixed.Code);
    }

    [Fact]
    public async Task WithoutALimitThreeNoticesInOneDayAreAllDelivered()
    {
        await using var f = new Fixture();
        var task = await f.Service.CreateAsync(await f.NewConversation(), Objective, ["task"], 60, default);
        for (var round = 1; round <= 3; round++)
        {
            f.Researcher.Rounds.Enqueue(Round(Fact($"event-{round}", "announced", $"Anúncio número {round} do torneio.")));
            f.Clock.Advance(TimeSpan.FromMinutes(60));
            Assert.True(await f.Processor.ProcessNextAsync(default));
        }

        Assert.Equal(3, (await f.Service.HistoryAsync(task.Id, 20, default)).Count(item => item.Outcome == "notified"));
    }

    [Fact]
    public async Task AnOptionalLimitIsEnforcedAndCanBeRemoved()
    {
        await using var f = new Fixture();
        var task = await f.Service.CreateAsync(await f.NewConversation(), Objective, ["task"], 60, default, maxNoticesPerDay: 1);

        f.Researcher.Rounds.Enqueue(Round(Fact("event-1", "announced", "Primeiro anúncio do torneio.")));
        f.Clock.Advance(TimeSpan.FromMinutes(60));
        Assert.True(await f.Processor.ProcessNextAsync(default));

        f.Researcher.Rounds.Enqueue(Round(Fact("event-2", "announced", "Segundo anúncio do torneio.")));
        f.Clock.Advance(TimeSpan.FromMinutes(60));
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Single(f.Researcher.Calls);
        Assert.Contains(await f.Service.HistoryAsync(task.Id, 20, default), item => item.Reason == "daily_limit_reached");
        // The limited round never asked the model, so its queued answer is discarded here.
        f.Researcher.Rounds.Clear();

        var cleared = await f.Service.UpdateAsync(task.Id, null, null, null, null, default, clearNoticeLimit: true);
        Assert.Null(cleared.MaxNoticesPerDay);
        f.Researcher.Rounds.Enqueue(Round(Fact("event-3", "announced", "Terceiro anúncio do torneio.")));
        f.Clock.Advance(TimeSpan.FromMinutes(60));
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(2, (await f.Service.HistoryAsync(task.Id, 20, default)).Count(item => item.Outcome == "notified"));
    }

    [Fact]
    public async Task UpdateCanSetALimitAndAWeeklyIntervalOnATask()
    {
        await using var f = new Fixture();
        var task = await f.Service.CreateAsync(await f.NewConversation(), Objective, ["task"], null, default);
        Assert.Null(task.MaxNoticesPerDay);

        var updated = await f.Service.UpdateAsync(task.Id, null, null, 10080, null, default, maxNoticesPerDay: 5);

        Assert.Equal(5, updated.MaxNoticesPerDay);
        Assert.Equal(10080, updated.IntervalMinutes);
    }

    private static SentinelTaskRound Round(params SentinelTaskFact[] facts) => new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero), facts, null);

    private static SentinelTaskFact Fact(string factKey, string materialKey, string text) =>
        new(factKey, materialKey, text, [new("Six Oficial", "six.example.test", "https://six.example.test/" + factKey)]);

    private sealed class Fixture : IAsyncDisposable
    {
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public TestClock Clock { get; } = new();
        public FakeResearcher Researcher { get; } = new();
        public SentinelService Service { get; }
        public SentinelProcessor Processor { get; }

        public Fixture()
        {
            var transactions = new ReminderInterventionStore(Db, Clock);
            ISentinelSource[] sources = [new TaskSource(Researcher, NullLogger<TaskSource>.Instance), new BaselineGmail()];
            Service = new(Db, transactions, sources, Clock);
            Processor = new(Db, transactions, sources, new UnexpectedEvaluator(), Clock);
        }

        public async Task<Guid> NewConversation()
        {
            var conversation = new Conversation(Conversation.DefaultTitle);
            Db.Conversations.Add(conversation);
            await Db.SaveChangesAsync();
            return conversation.Id;
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class FakeResearcher : ISentinelTaskResearcher
    {
        public Queue<SentinelTaskRound> Rounds { get; } = new();
        public List<int> Calls { get; } = [];

        public Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            Calls.Add(maximum);
            return Task.FromResult(Rounds.Count > 0 ? Rounds.Dequeue() : new SentinelTaskRound(DateTimeOffset.UtcNow, [], null));
        }
    }

    private sealed class BaselineGmail : ISentinelSource
    {
        public string Kind => "gmail";
        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
            Task.FromResult(new SentinelSourceBatch("gmail-baseline", []));
        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class UnexpectedEvaluator : ISentinelEvaluator
    {
        public Task<SentinelAssessment> AssessAsync(string objective, SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();
        public Task<SentinelAssessment> AssessGeneralAsync(SentinelObservation observation, IReadOnlyList<SentinelPrior> history,
            DateTimeOffset now, CancellationToken ct, int? waitedMinutes = null, string? sourceKind = null) => throw new NotSupportedException();
        public Task<SentinelAssessment> AssessCalendarAsync(SentinelObservation observation, IReadOnlyList<SentinelPrior> history,
            DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();
    }
}
