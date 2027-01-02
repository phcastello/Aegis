// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Observability;
using Aegis.Application.Sentinels;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class TechnologyNewsSentinelTests
{
    private const string Interests = "Chips de inferência e lançamentos de modelos.";
    private const string Headline = "Lume compra a NanoChip";
    private const string Summary =
        "A Lume comprou a NanoChip, que implementa modelos diretamente no silício. A compra pode acelerar a inferência local.";
    private const string OtherSummary =
        "A Orbit lançou um satélite que processa imagens a bordo. Dados de observação chegam mais rápido à Terra.";

    [Fact]
    public async Task NewsIsIndependentOfGmailAndKeepsItsIdPreferencesAndHistoryAcrossPause()
    {
        await using var f = new Fixture();
        var news = await f.Service.EnableTechnologyNewsAsync(Interests, default);
        Assert.True(news.IsGeneral);
        Assert.Equal(TechnologyNewsSource.SourceKind, Assert.Single(news.Sources));
        Assert.Equal(360, news.IntervalMinutes);
        var enabledAgain = await f.Service.EnableTechnologyNewsAsync(null, default);
        Assert.Equal(news.Id, enabledAgain.Id);
        Assert.Equal(Interests, enabledAgain.Objective);
        Assert.Equal(news.NextRunAt, enabledAgain.NextRunAt);
        Assert.Equal(0, f.Feeds.Reads);
        Assert.Empty(f.Selector.Calls);
        Assert.Empty(await f.Db.ChatMessages.ToArrayAsync());

        f.SetStory("lume", "nanochip");
        Assert.True(await f.Processor.ProcessNextAsync(default));
        var original = Assert.Single(await Notices(f, news.Id));
        var paused = await f.Service.UpdateAsync(news.Id, null, null, null, "paused", default);
        Assert.Equal("paused", paused.State);
        Assert.Null(paused.NextRunAt);
        f.Clock.Advance(TimeSpan.FromHours(6));
        Assert.False(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(1, f.Feeds.Reads);

        var resumed = await f.Service.UpdateAsync(news.Id, null, null, null, "active", default);
        Assert.Equal(news.Id, resumed.Id);
        Assert.Equal(Interests, resumed.Objective);
        Assert.Equal(1, f.Feeds.Reads);
        Assert.Equal(original, Assert.Single(await Notices(f, news.Id)));

        var gmail = await f.Service.EnableGeneralGmailAsync(default);
        Assert.NotEqual(news.Id, gmail.Id);
        Assert.True(gmail.IsGeneral);
        Assert.Equal("gmail", Assert.Single(gmail.Sources));
        Assert.Equal(1, f.Gmail.Reads);
        Assert.Equal(2, (await f.Service.ListAsync(default)).Count);
        Assert.True((await f.Db.Conversations.SingleAsync()).IsPrimary);

        var changed = await f.Service.EnableTechnologyNewsAsync("Mais hardware de borda.", default);
        Assert.Equal(news.Id, changed.Id);
        Assert.Equal("Mais hardware de borda.", changed.Objective);
        Assert.Equal(1, f.Feeds.Reads);
        Assert.Equal(original, Assert.Single(await Notices(f, news.Id)));
    }

    [Fact]
    public async Task VerifiedStoryKeepsBothLinksInChatAndReadsOnlyTheSummary()
    {
        await using var f = new Fixture();
        var activated = await f.Service.EnableTechnologyNewsAsync(Interests, default);
        var start = f.Clock.GetUtcNow();
        var sources = f.SetStory("lume", "nanochip");
        Assert.True(await f.Processor.ProcessNextAsync(default));

        var message = await f.Db.ChatMessages.SingleAsync();
        Assert.True(message.IsProactive);
        Assert.Equal((await f.Db.Conversations.SingleAsync()).Id, message.ConversationId);
        Assert.StartsWith(Summary + "\n", message.Content);
        foreach (var source in sources)
            Assert.Contains($"[{source.Publisher}](<{source.Url}>)", message.Content);

        var outbox = await f.Db.Set<ProactiveNotification>().SingleAsync();
        Assert.Equal(message.Id, outbox.MessageId);
        Assert.Equal(message.ConversationId, outbox.ConversationId);
        Assert.Equal(new SentinelNotificationPreview(Headline, Summary),
            SentinelNotificationPreview.ReadMetadata(message.MetadataJson));
        using var metrics = new AegisMetrics();
        using var turns = new ActiveTurnRegistry(metrics);
        var speech = new RecordingSpeech();
        var voice = new VoiceService(f.Db, turns, speech, new VoiceStatusCache(speech));
        await using var stream = await voice.StartSpeechAsync(new(Guid.NewGuid(), Guid.NewGuid(), message.Id));
        Assert.Equal(Summary, speech.LastRequest?.Text);

        var original = Assert.Single(await Notices(f, activated.Id));
        Assert.Equal("notified", original.Outcome);
        Assert.Equal("independent_sources", original.Reason);
        Assert.Equal(message.Id, original.MessageId);
        Assert.Equal(sources[0].Url, original.ReferenceUrl);
        var firstCursor = (await f.Db.SentinelSourceStates.SingleAsync()).Cursor;
        Assert.Equal(start.AddHours(6), Assert.Single(await f.Service.ListAsync(default)).NextRunAt);
        f.Clock.Advance(TimeSpan.FromMinutes(359));
        Assert.False(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(1, f.Feeds.Reads);

        // The same confirmed development can show up under new URLs in a new feed snapshot.
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        f.SetStory("lume", "nanochip", slug: "nanochip-new-urls");
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.NotEqual(firstCursor, (await f.Db.SentinelSourceStates.SingleAsync()).Cursor);
        Assert.Equal(2, f.Selector.Calls.Count);
        Assert.Equal("lume", Assert.Single(f.Selector.Calls[1].Previous).FactKey);
        Assert.Equal(1, await f.Db.ChatMessages.CountAsync());
        Assert.Equal(1, await f.Db.Set<ProactiveNotification>().CountAsync());
        Assert.Equal(original, Assert.Single(await Notices(f, activated.Id)));
    }

    [Fact]
    public async Task VolumeBudgetPersistsAcrossPollsAndOpensAfterTheOldestNoticeAgesOut()
    {
        await using var f = new Fixture();
        var news = await f.Service.EnableTechnologyNewsAsync(null, default);
        f.SetStory("first", "announced");
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(2, Assert.Single(f.Selector.Calls).Maximum);

        f.Clock.Advance(TimeSpan.FromHours(6));
        var next = f.SetStory("second", "announced");
        f.Selector.Stories = [.. f.Selector.Stories, Story("third", "announced", next)];
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(1, f.Selector.Calls[1].Maximum);
        Assert.Equal(2, await f.Db.Set<ProactiveNotification>().CountAsync());

        f.Clock.Advance(TimeSpan.FromHours(6));
        f.SetStory("fourth", "announced");
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(2, f.Feeds.Reads);
        Assert.Equal(2, f.Selector.Calls.Count);
        Assert.Equal(2, await f.Db.Set<ProactiveNotification>().CountAsync());

        f.Clock.Advance(TimeSpan.FromHours(12) + TimeSpan.FromMinutes(1));
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(3, f.Feeds.Reads);
        Assert.Equal(1, f.Selector.Calls[2].Maximum);
        Assert.Equal(3, await f.Db.Set<ProactiveNotification>().CountAsync());
        var history = await Notices(f, news.Id);
        Assert.Equal(2, history.Count(item => item.Outcome == "notified" && item.DecidedAt >= f.Clock.GetUtcNow().AddDays(-1)));
    }

    [Fact]
    public async Task RepeatedSilentRoundsRecordTheirReasonOnceAndShowTheLatestInTheList()
    {
        await using var f = new Fixture();
        var news = await f.Service.EnableTechnologyNewsAsync(Interests, default);
        f.Feeds.Articles = [];
        Assert.True(await f.Processor.ProcessNextAsync(default));
        f.Clock.Advance(TimeSpan.FromHours(6));
        Assert.True(await f.Processor.ProcessNextAsync(default));

        var silent = (await f.Service.HistoryAsync(news.Id, 5, default)).Where(item => item.Outcome == "round_silent").ToArray();
        var round = Assert.Single(silent);
        Assert.Equal("no_fresh_articles", round.Reason);
        var latest = Assert.Single(await f.Service.ListAsync(default)).LastRound;
        Assert.Equal(("round_silent", "no_fresh_articles"), (latest?.Outcome, latest?.Reason));
    }

    [Theory]
    [InlineData("nolinks")]
    [InlineData("old")]
    [InlineData("future")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("control")]
    public async Task AStoryWithoutSafeStructureIsKeptSilentByTheWorker(string flaw)
    {
        await using var f = new Fixture();
        var news = await f.Service.EnableTechnologyNewsAsync(Interests, default);
        var sources = f.SetStory("lume", "nanochip");
        var now = f.Clock.GetUtcNow();
        var story = flaw switch
        {
            "nolinks" => new TechnologyNewsStory("lume", "nanochip", Headline, Summary, now.AddMinutes(-2), []),
            "old" => Story("lume", "nanochip", sources) with { ObservedAt = now.AddHours(-49) },
            "future" => Story("lume", "nanochip", sources) with { ObservedAt = now.AddMinutes(5) },
            "short" => Story("lume", "nanochip", sources) with { Summary = "Oi" },
            "long" => Story("lume", "nanochip", sources) with { Summary = new string('a', 401) },
            _ => Story("lume", "nanochip", sources) with { Summary = "A Lume comprou\u0007 a NanoChip." }
        };
        f.Selector.Stories = [story];
        Assert.True(await f.Processor.ProcessNextAsync(default));

        Assert.Equal(0, await f.Db.ChatMessages.CountAsync());
        var decision = Assert.Single(await Notices(f, news.Id));
        Assert.Equal(("silent", "unverified_evidence"), (decision.Outcome, decision.Reason));
    }

    [Fact]
    public async Task OneLinkIsEnoughForANotice()
    {
        await using var f = new Fixture();
        await f.Service.EnableTechnologyNewsAsync(Interests, default);
        var sources = f.SetStory("lume", "nanochip");
        f.Selector.Stories = [Story("lume", "nanochip", [sources[0]])];
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Equal(1, await f.Db.ChatMessages.CountAsync());
    }

    [Fact]
    public async Task StoriesOfOneRoundArriveAsOneMessageInSelectionOrder()
    {
        await using var f = new Fixture();
        var news = await f.Service.EnableTechnologyNewsAsync(Interests, default);
        var first = f.SetStory("lume", "nanochip");
        var second = f.SetStory("orbit", "satellite", slug: "orbit");
        f.Selector.Stories = [Story("lume", "nanochip", first), Story("orbit", "satellite", second) with { Summary = OtherSummary }];
        Assert.True(await f.Processor.ProcessNextAsync(default));

        var message = await f.Db.ChatMessages.SingleAsync();
        Assert.Contains(Summary + "\n\n### Fontes\n\n", message.Content);
        Assert.Contains(OtherSummary + "\n\n### Fontes\n\n", message.Content);
        Assert.True(message.Content.IndexOf(Summary, StringComparison.Ordinal) < message.Content.IndexOf(OtherSummary, StringComparison.Ordinal));
        foreach (var source in first.Concat(second))
            Assert.Contains($"[{source.Publisher}](<{source.Url}>)", message.Content);
        Assert.Equal(message.Id, Assert.Single(await f.Db.Set<ProactiveNotification>().ToArrayAsync()).MessageId);
        Assert.Equal(SentinelNotificationPreview.FromSummary(Summary + " " + OtherSummary),
            SentinelNotificationPreview.ReadMetadata(message.MetadataJson));

        using var metrics = new AegisMetrics();
        using var turns = new ActiveTurnRegistry(metrics);
        var speech = new RecordingSpeech();
        var voice = new VoiceService(f.Db, turns, speech, new VoiceStatusCache(speech));
        await using var stream = await voice.StartSpeechAsync(new(Guid.NewGuid(), Guid.NewGuid(), message.Id));
        Assert.Equal(Summary + " " + OtherSummary, speech.LastRequest?.Text);

        var notices = await Notices(f, news.Id);
        Assert.Equal(2, notices.Length);
        Assert.All(notices, item => Assert.Equal(("notified", (Guid?)message.Id), (item.Outcome, item.MessageId)));
    }

    [Fact]
    public async Task RoundNeverExceedsTheDailyNewsLimitEvenIfTheSourceOverDelivers()
    {
        await using var f = new Fixture();
        var transactions = new ReminderInterventionStore(f.Db, f.Clock);
        ISentinelSource[] sources = [new OverDeliveredNews(f.Clock)];
        var service = new SentinelService(f.Db, transactions, sources, f.Clock);
        var processor = new SentinelProcessor(f.Db, transactions, sources, new UnexpectedGmailEvaluator(), f.Clock);
        var news = await service.EnableTechnologyNewsAsync(Interests, default);
        Assert.True(await processor.ProcessNextAsync(default));

        Assert.Equal(1, await f.Db.ChatMessages.CountAsync());
        var history = await Notices(f, news.Id);
        Assert.Equal(TechnologyNewsSource.MaximumDailyNotices, history.Count(item => item.Outcome == "notified"));
        var silent = Assert.Single(history, item => item.Outcome == "silent");
        Assert.Equal("news_volume_limit", silent.Reason);
    }

    [Fact]
    public async Task TheWorkerLimitCountsTheLastTwentyFourHoursAndOpensAfterThem()
    {
        await using var f = new Fixture();
        var transactions = new ReminderInterventionStore(f.Db, f.Clock);
        var source = new OverDeliveredNews(f.Clock) { Count = 2 };
        ISentinelSource[] sources = [source];
        var service = new SentinelService(f.Db, transactions, sources, f.Clock);
        var processor = new SentinelProcessor(f.Db, transactions, sources, new UnexpectedGmailEvaluator(), f.Clock);
        var news = await service.EnableTechnologyNewsAsync(Interests, default);
        Assert.True(await processor.ProcessNextAsync(default));

        // Six hours later two notices are still inside the window, so a source that ignores the allowance is held back.
        f.Clock.Advance(TimeSpan.FromHours(6));
        source.Offset = 2; source.Count = 1;
        Assert.True(await processor.ProcessNextAsync(default));
        var held = await Notices(f, news.Id);
        Assert.Equal(2, held.Count(item => item.Outcome == "notified"));
        Assert.Equal("news_volume_limit", Assert.Single(held, item => item.Outcome == "silent").Reason);

        // Once the first two notices are more than 24 hours old, the next one goes out.
        f.Clock.Advance(TimeSpan.FromHours(18) + TimeSpan.FromMinutes(1));
        source.Offset = 3;
        Assert.True(await processor.ProcessNextAsync(default));
        Assert.Equal(3, (await Notices(f, news.Id)).Count(item => item.Outcome == "notified"));
    }

    [Fact]
    public async Task TheSourceNeverReturnsMoreNoticesThanTheMaximum()
    {
        await using var f = new Fixture();
        var source = new TechnologyNewsSource(f.Feeds, f.Selector, f.Clock);
        var sources = f.SetStory("a", "x");
        f.Selector.Stories = [Story("a", "x", sources), Story("b", "x", sources), Story("c", "x", sources)];
        var batch = await source.ReadAsync(null, null, new("IA", [], 5), default);
        Assert.Equal(2, batch.Observations.Count);
    }

    private static TechnologyNewsStory Story(string fact, string material, TechnologyNewsArticle[] sources) =>
        new(fact, material, Headline, Summary, sources.Max(source => source.PublishedAt), sources);

    // Round outcomes are history too; these assertions read the notices and the silent decisions only.
    private static async Task<SentinelHistoryItem[]> Notices(Fixture f, Guid id) =>
        (await f.Service.HistoryAsync(id, 5, default)).Where(item => item.Outcome is not ("round_selected" or "round_silent")).ToArray();

    // Stands in for a source that ignores the daily allowance, so the worker's own limit is what holds.
    [Fact]
    public async Task TheInitiativeIsFixedDailyUniqueAndKeepsItsLedgerWhenResumed()
    {
        await using var f = new Fixture();
        var transactions = new ReminderInterventionStore(f.Db, f.Clock);
        var service = new SentinelService(f.Db, transactions, [new StubInitiative()], f.Clock);
        var conversation = new Conversation(Conversation.DefaultTitle);
        f.Db.Conversations.Add(conversation);
        await f.Db.SaveChangesAsync();

        var created = await service.CreateAsync(conversation.Id, "", [InitiativeSource.SourceKind], null, default);
        Assert.Equal(InitiativeSource.Objective, created.Objective);
        Assert.Equal(1440, created.IntervalMinutes);
        await Assert.ThrowsAsync<SentinelException>(() => service.CreateAsync(conversation.Id, "", [InitiativeSource.SourceKind], null, default));
        await Assert.ThrowsAsync<SentinelException>(() => service.CreateAsync(conversation.Id, "", [InitiativeSource.SourceKind], 60, default));

        var state = await f.Db.SentinelSourceStates.SingleAsync();
        state.Cursor = "[{\"ledger\":true}]";
        await f.Db.SaveChangesAsync();
        await service.UpdateAsync(created.Id, null, null, null, "paused", default);
        await service.UpdateAsync(created.Id, null, null, null, "active", default);
        Assert.Equal("[{\"ledger\":true}]", (await f.Db.SentinelSourceStates.AsNoTracking().SingleAsync()).Cursor);
    }

    private sealed class StubInitiative : ISentinelSource
    {
        public string Kind => InitiativeSource.SourceKind;
        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
            Task.FromResult(new SentinelSourceBatch("initiative:v1", []));
        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) => Task.FromResult<SentinelObservation?>(null);
    }

    private sealed class OverDeliveredNews(TimeProvider clock) : ISentinelSource
    {
        public string Kind => TechnologyNewsSource.SourceKind;
        public int Offset { get; set; }
        public int Count { get; set; } = 3;

        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct)
        {
            var now = clock.GetUtcNow();
            var observations = Enumerable.Range(1 + Offset, Count).Select(i =>
            {
                var fact = new SentinelConfirmedFact($"fact{i}", $"material{i}",
                    [new SentinelEvidenceLink("Circuito Diário", "circuito", $"https://circuito.example.test/{i}")]);
                return new SentinelObservation($"story:{i}", fact.FactKey, now.AddMinutes(-2), Headline, "", Summary, null,
                    fact.Links[0].Url, ConfirmedFact: fact);
            }).ToArray();
            return Task.FromResult(new SentinelSourceBatch("snapshot-over" + Offset, observations, Round: TechnologyNewsSource.StoriesSelected));
        }

        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) => Task.FromResult<SentinelObservation?>(null);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public TestClock Clock { get; } = new();
        public FakeFeeds Feeds { get; } = new();
        public FakeSelector Selector { get; } = new();
        public BaselineGmail Gmail { get; } = new();
        public SentinelService Service { get; }
        public SentinelProcessor Processor { get; }

        public Fixture()
        {
            var transactions = new ReminderInterventionStore(Db, Clock);
            ISentinelSource[] sources = [new TechnologyNewsSource(Feeds, Selector, Clock), Gmail];
            Service = new(Db, transactions, sources, Clock);
            Processor = new(Db, transactions, sources, new UnexpectedGmailEvaluator(), Clock);
        }

        public TechnologyNewsArticle[] SetStory(string fact, string material, string? slug = null)
        {
            var at = Clock.GetUtcNow().AddMinutes(-2);
            var path = slug ?? fact + "-" + material;
            TechnologyNewsArticle[] sources =
            [
                new("Circuito Diário", "circuito", $"https://circuito.example.test/{path}", at, Headline, Summary),
                new("Silício Hoje", "silicio", $"https://silicio.example.test/{path}", at, Headline,
                    "A NanoChip desenvolve chips que executam modelos no silício. Ela foi adquirida pela Lume.")
            ];
            Feeds.Articles = sources;
            Selector.Stories = [Story(fact, material, sources)];
            return sources;
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class FakeFeeds : ITechnologyNewsFeedReader
    {
        public int Reads { get; private set; }
        public IReadOnlyList<TechnologyNewsArticle> Articles { get; set; } = [];

        public Task<IReadOnlyList<TechnologyNewsArticle>> ReadAsync(DateTimeOffset now, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(Articles);
        }
    }

    private sealed class FakeSelector : ITechnologyNewsSelector
    {
        public List<(IReadOnlyList<SentinelKnownFact> Previous, int Maximum)> Calls { get; } = [];
        public IReadOnlyList<TechnologyNewsStory> Stories { get; set; } = [];

        public Task<TechnologyNewsSelection> SelectAsync(string interests, IReadOnlyList<TechnologyNewsArticle> articles,
            IReadOnlyList<SentinelKnownFact> previous, DateTimeOffset now, int maximum, CancellationToken ct)
        {
            Calls.Add((previous, maximum));
            return Task.FromResult(new TechnologyNewsSelection(Stories, Stories.Count == 0 ? "all_rejected" : null));
        }
    }

    private sealed class BaselineGmail : ISentinelSource
    {
        public string Kind => "gmail";
        public int Reads { get; private set; }

        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(new SentinelSourceBatch("gmail-baseline", []));
        }

        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class UnexpectedGmailEvaluator : ISentinelEvaluator
    {
        public Task<SentinelAssessment> AssessAsync(string objective, SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();

        public Task<SentinelAssessment> AssessGeneralAsync(SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, int? waitedMinutes = null, string? sourceKind = null) =>
            throw new NotSupportedException();

        public Task<SentinelAssessment> AssessCalendarAsync(SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();
    }

    private sealed class RecordingSpeech : IAegisSpeechClient
    {
        public SpeechRequest? LastRequest { get; private set; }

        public Task<SpeechStreamResponse> StreamSpeechAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new SpeechStreamResponse(new MemoryStream([0, 1]), new("pcm_s16le", 24000, 1, "test")));
        }

        public Task CancelAsync(string nativeSpeechRequestId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<SpeechServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
