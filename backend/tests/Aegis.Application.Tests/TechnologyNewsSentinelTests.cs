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
        "A Lume comprou a NanoChip, que grava modelos de inteligência artificial em seus chips. Para trocar o modelo, é preciso trocar o chip.";
    private const string Speech =
        "Uma atualização sobre a NanoChip. A Lume comprou a empresa e sua tecnologia, que grava o modelo de inteligência artificial no circuito. Para trocar o modelo, é preciso trocar o chip.";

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
        var original = Assert.Single(await f.Service.HistoryAsync(news.Id, 5, default));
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
        Assert.Equal(original, Assert.Single(await f.Service.HistoryAsync(news.Id, 5, default)));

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
        Assert.Equal(original, Assert.Single(await f.Service.HistoryAsync(news.Id, 5, default)));
    }

    [Fact]
    public async Task VerifiedStoryKeepsTheLeadAndLinksInChatAndReadsTheConversationalVersion()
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
        Assert.Equal(Speech, speech.LastRequest?.Text);

        var original = Assert.Single(await f.Service.HistoryAsync(activated.Id, 5, default));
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
        Assert.Equal(original, Assert.Single(await f.Service.HistoryAsync(activated.Id, 5, default)));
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
        var history = await f.Service.HistoryAsync(news.Id, 5, default);
        Assert.Equal(2, history.Count(item => item.Outcome == "notified" && item.DecidedAt >= f.Clock.GetUtcNow().AddDays(-1)));
    }

    [Fact]
    public async Task OneOriginCannotAuthorizeAnAlertEvenWhenAnotherOutletHasAnUnrelatedArticle()
    {
        await using var f = new Fixture();
        var news = await f.Service.EnableTechnologyNewsAsync(null, default);
        var sources = f.SetStory("lume", "nanochip");
        var sameOrigin = sources[1] with { OriginGroup = sources[0].OriginGroup };
        f.Feeds.Articles = [sources[0], sameOrigin];
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Empty(f.Selector.Calls);
        Assert.Empty(await f.Service.HistoryAsync(news.Id, 5, default));

        f.Clock.Advance(TimeSpan.FromHours(6));
        var unrelated = sources[1] with { Url = "https://silicio.example.test/unrelated", Title = "Outro assunto" };
        f.Feeds.Articles = [sources[0], sameOrigin, unrelated];
        f.Selector.Stories = [Story("lume", "nanochip", [sources[0], sameOrigin])];
        Assert.True(await f.Processor.ProcessNextAsync(default));
        Assert.Single(f.Selector.Calls);
        var decision = Assert.Single(await f.Service.HistoryAsync(news.Id, 5, default));
        Assert.Equal("silent", decision.Outcome);
        Assert.Equal("unverified_evidence", decision.Reason);
        Assert.Null(decision.MessageId);
        Assert.Empty(await f.Db.ChatMessages.ToArrayAsync());
        Assert.Empty(await f.Db.Set<ProactiveNotification>().ToArrayAsync());
    }

    private static TechnologyNewsStory Story(string fact, string material, TechnologyNewsArticle[] sources) =>
        new(fact, material, Headline, Summary, sources.Max(source => source.PublishedAt), sources, Speech);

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

        public Task<IReadOnlyList<TechnologyNewsStory>> SelectAsync(string interests, IReadOnlyList<TechnologyNewsArticle> articles,
            IReadOnlyList<SentinelKnownFact> previous, DateTimeOffset now, int maximum, CancellationToken ct)
        {
            Calls.Add((previous, maximum));
            return Task.FromResult(Stories);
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
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();

        public Task<SentinelAssessment> AssessGeneralAsync(SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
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
