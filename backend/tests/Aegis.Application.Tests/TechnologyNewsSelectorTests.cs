// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class TechnologyNewsSelectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 7, 16, 0, 0, TimeSpan.Zero);
    private const string Announced = "AMD signed a definitive agreement to acquire Taalas.";
    private const string Reported = "AMD agreed to buy Taalas, a designer of model-specific inference chips.";
    private const string StorySummary = "A AMD fechou um acordo para comprar a Taalas. A empresa fabrica chips dedicados para executar modelos de IA.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task SelectsTheStoryAndKeepsTheLinksOfEveryArticleItCites()
    {
        var articles = AnnouncementArticles();
        var model = new FixtureModel(Stories(Agreement([1, 2])));
        var selection = await new TechnologyNewsSelector(model).SelectAsync("IA local e hardware.", articles, [], Now, 2, default);

        var story = Assert.Single(selection.Stories);
        Assert.Null(selection.SilentReason);
        Assert.Equal("amd-taalas", story.FactKey);
        Assert.Equal("agreement", story.MaterialKey);
        Assert.Equal(StorySummary, story.Summary);
        Assert.Equal(articles[0].PublishedAt, story.ObservedAt);
        Assert.Equal(articles.Select(article => article.Url), story.Sources.Select(article => article.Url));

        var request = Assert.IsType<ModelToolRequest>(model.Request);
        Assert.Empty(request.Tools);
        Assert.Equal(1, request.MaxIterations);
        var input = JsonSerializer.Deserialize<JsonElement>(request.Request.InputItems![1].GetProperty("content").GetString()!);
        Assert.Equal(Announced, input.GetProperty("articles")[0].GetProperty("excerpt").GetString());
        Assert.Contains("sentinel_news_evidence_redacted", JsonSerializer.Serialize(request.Request.AuditInputItems));
        Assert.DoesNotContain(articles[0].Url, JsonSerializer.Serialize(request.Request.AuditInputItems));
    }

    [Theory]
    [InlineData("[0]")]
    [InlineData("[3]")]
    [InlineData("[]")]
    [InlineData("[1,2,1,2,1]")]
    public async Task SourcesMustNameReceivedArticlesAndAtMostFour(string sources)
    {
        var raw = $$"""{"stories":[{"factKey":"amd-taalas","materialKey":"agreement","title":"AMD compra a Taalas","summary":"{{StorySummary}}","sources":{{sources}}}]}""";
        var selection = await SelectAsync(new FixtureModel(raw), AnnouncementArticles());
        Assert.Empty(selection.Stories);
        Assert.Equal("all_rejected", selection.SilentReason);
    }

    [Fact]
    public async Task ControlAndLineSeparatorCharactersInTheTextAreRejected()
    {
        foreach (var bad in new[] { "A AMD\u0007 comprou.", "A AMD\u2028 comprou." })
        {
            var raw = JsonSerializer.Serialize(new { stories = new[] { new { factKey = "amd-taalas", materialKey = "agreement",
                title = "AMD compra a Taalas", summary = bad, sources = new[] { 1 } } } }, Json);
            var selection = await SelectAsync(new FixtureModel(raw), AnnouncementArticles());
            Assert.Equal("all_rejected", selection.SilentReason);
        }
    }

    [Fact]
    public async Task RepeatedSourceNumbersKeepOneLinkPerArticle()
    {
        var selection = await SelectAsync(new FixtureModel(Stories(Agreement([1, 1, 2]))), AnnouncementArticles());
        Assert.Equal(2, Assert.Single(selection.Stories).Sources.Count);
    }

    [Theory]
    [InlineData("{\"status\":\"incomplete\"}", false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    public async Task IncompleteIgnoredOrToolCallResponsesAreInvalidOutput(string? metadata, bool ignored, bool toolCall) =>
        await Assert.ThrowsAsync<SentinelSourceException>(() =>
            SelectAsync(new FixtureModel(Stories(Agreement([1])), metadata, ignored, toolCall), AnnouncementArticles()));

    [Fact]
    public async Task OversizedOutputIsInvalidOutput() =>
        await Assert.ThrowsAsync<SentinelSourceException>(() =>
            SelectAsync(new FixtureModel(Stories(Agreement([1])) + new string(' ', 12_001)), AnnouncementArticles()));

    [Fact]
    public async Task NullProposalsAreCountedAndTheRoundIsAllRejected()
    {
        var selection = await SelectAsync(new FixtureModel("""{"stories":[null]}"""), AnnouncementArticles());
        Assert.Equal("all_rejected", selection.SilentReason);
    }

    [Fact]
    public async Task OnlyFreshPublicHttpsArticlesAreSentToTheModel()
    {
        var good = Article("company", "publisher.example", "Fresh", Announced, 1);
        var articles = new[]
        {
            good,
            good with { Url = "https://publisher.example/old", PublishedAt = Now.AddDays(-3) },
            good with { Url = "https://publisher.example/future", PublishedAt = Now.AddHours(1) },
            good with { Url = "http://publisher.example/plain" },
            good with { Url = "https://10.0.0.1/ip" },
            good with { Url = "https://localhost/loop" }
        };
        var model = new FixtureModel("""{"stories":[]}""");
        await SelectAsync(model, articles);
        var input = JsonSerializer.Deserialize<JsonElement>(model.Request!.Request.InputItems![1].GetProperty("content").GetString()!);
        Assert.Equal(good.Url, Assert.Single(input.GetProperty("articles").EnumerateArray()).GetProperty("url").GetString());
    }

    [Fact]
    public async Task AKeyOverOneHundredTwentyEightCharactersIsRejected()
    {
        var raw = JsonSerializer.Serialize(new { stories = new[] { new { factKey = new string('a', 129), materialKey = "agreement",
            title = "AMD compra a Taalas", summary = "A AMD fechou um acordo.", sources = new[] { 1 } } } }, Json);
        var selection = await SelectAsync(new FixtureModel(raw), AnnouncementArticles());
        Assert.Empty(selection.Stories);
        Assert.Equal("all_rejected", selection.SilentReason);
    }

    [Fact]
    public async Task ASummaryOverFourHundredCharactersIsRejected()
    {
        var raw = JsonSerializer.Serialize(new { stories = new[] { new { factKey = "amd-taalas", materialKey = "agreement",
            title = "AMD compra a Taalas", summary = new string('a', 401), sources = new[] { 1 } } } }, Json);
        var selection = await SelectAsync(new FixtureModel(raw), AnnouncementArticles());
        Assert.Empty(selection.Stories);
        Assert.Equal("all_rejected", selection.SilentReason);
    }

    [Theory]
    [InlineData("Bad Key", "agreement", "AMD compra a Taalas", "A AMD fechou um acordo para comprar a Taalas.")]
    [InlineData("amd-taalas", "agreement with spaces", "AMD compra a Taalas", "A AMD fechou um acordo para comprar a Taalas.")]
    [InlineData("amd-taalas", "agreement", "AM", "A AMD fechou um acordo para comprar a Taalas.")]
    [InlineData("amd-taalas", "agreement", "Título que ultrapassa o limite de cinquenta e cinco caracteres aqui", "A AMD fechou um acordo para comprar a Taalas.")]
    [InlineData("amd-taalas", "agreement", "AMD compra a Taalas", "Veja https://example.test/nota para detalhes.")]
    [InlineData("amd-taalas", "agreement", "AMD compra a Taalas", "A **AMD** fechou um acordo para comprar a Taalas.")]
    [InlineData("amd-taalas", "agreement", "AMD compra a Taalas", "")]
    public async Task KeysTitleAndSummaryMustBeStructurallyValid(string factKey, string materialKey, string title, string summary)
    {
        var raw = JsonSerializer.Serialize(new { stories = new[] { new { factKey, materialKey, title, summary, sources = new[] { 1 } } } }, Json);
        var selection = await SelectAsync(new FixtureModel(raw), AnnouncementArticles());
        Assert.Empty(selection.Stories);
        Assert.Equal("all_rejected", selection.SilentReason);
    }

    [Fact]
    public async Task UnknownFieldsAndAJsonFenceAreTolerated()
    {
        var raw = "```json\n" + Stories(Agreement([1])).Replace("\"sources\"", "\"basis\":\"anything\",\"sources\"") + "\n```";
        Assert.Single((await SelectAsync(new FixtureModel(raw), AnnouncementArticles())).Stories);
    }

    [Fact]
    public async Task UnparseableOutputThrowsSoTheRoundRecordsAnInvalidOutput()
    {
        var error = await Assert.ThrowsAsync<SentinelSourceException>(() =>
            SelectAsync(new FixtureModel("não é JSON"), AnnouncementArticles()));
        Assert.Equal("sentinel_invalid_news_selection", error.Message);
    }

    [Fact]
    public async Task SilenceIsAnAllowedAnswer()
    {
        var selection = await SelectAsync(new FixtureModel(Stories()), AnnouncementArticles());
        Assert.Empty(selection.Stories);
        Assert.Equal("nothing_proposed", selection.SilentReason);
    }

    [Fact]
    public async Task TwoProposalsForTheSameFactGiveOneStory()
    {
        var first = Agreement([1, 2]);
        var second = Agreement([2]) with { MaterialKey = "agreement-reported" };
        var selected = await SelectAsync(new FixtureModel(Stories(first, second)), AnnouncementArticles());
        Assert.Equal(first.MaterialKey, Assert.Single(selected.Stories).MaterialKey);
    }

    [Fact]
    public async Task KnownStateIsSilentAndAChangedStateIsStillSelected()
    {
        var previous = new SentinelKnownFact("amd-taalas", "agreement", "https://publisher.example/article", Now.AddDays(-1));
        Assert.Equal("all_duplicates", (await SelectAsync(new FixtureModel(Stories(Agreement([1, 2]))), AnnouncementArticles(), [previous])).SilentReason);

        var completed = Agreement([1, 2]) with { MaterialKey = "completed", Title = "AMD conclui compra da Taalas" };
        Assert.Equal("completed", Assert.Single((await SelectAsync(new FixtureModel(Stories(completed)), AnnouncementArticles(), [previous]))
            .Stories).MaterialKey);
    }

    [Fact]
    public async Task MaximumKeepsTheFirstValidatedStoryAndCanBeZero()
    {
        var articles = AnnouncementArticles().Concat(new[]
        {
            Article("quasar", "quasar.example", "Quasar sells a new accelerator", "Quasar sells an accelerator.", 3)
        }).ToArray();
        var raw = Stories(Agreement([1, 2]), Quasar([3]));
        var selection = await new TechnologyNewsSelector(new FixtureModel(raw)).SelectAsync("IA", articles, [], Now, 1, default);
        Assert.Equal("amd-taalas", Assert.Single(selection.Stories).FactKey);

        var none = await new TechnologyNewsSelector(new FixtureModel(raw)).SelectAsync("IA", articles, [], Now, 0, default);
        Assert.Equal("daily_limit_reached", none.SilentReason);
    }

    private static async Task<TechnologyNewsSelection> SelectAsync(FixtureModel model, TechnologyNewsArticle[] articles,
        IReadOnlyList<SentinelKnownFact>? previous = null) =>
        await new TechnologyNewsSelector(model).SelectAsync("IA e hardware", articles, previous ?? [], Now, 2, default);

    private static TechnologyNewsArticle[] AnnouncementArticles() =>
    [
        Article("company", "publisher.example", "AMD announces agreement for Taalas", Announced, 1),
        Article("independent-editorial", "tech.example", "Model-specific AI chip company gets a buyer", Reported, 2)
    ];

    private static TechnologyNewsArticle Article(string origin, string host, string title, string excerpt, int hoursOld) =>
        new(origin, origin, $"https://{host}/article", Now.AddHours(-hoursOld), title, excerpt);

    private static Choice Agreement(int[] sources) => new("amd-taalas", "agreement", "AMD anuncia acordo pela Taalas",
        StorySummary, sources);

    private static Choice Quasar(int[] sources) => new("quasar-accelerator", "available", "Quasar lança acelerador local",
        "A Quasar começou a vender seu acelerador para inferência local.", sources);

    private static string Stories(params Choice[] choices) => JsonSerializer.Serialize(new { stories = choices }, Json);

    private sealed record Choice(string FactKey, string MaterialKey, string Title, string Summary, int[] Sources);

    private sealed class FixtureModel(string content, string? metadata = null, bool ignored = false, bool toolCall = false) : IAegisModelClient
    {
        public ModelToolRequest? Request { get; private set; }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ModelToolResponse(content, "fixture", "fixture", ModelPurpose.Chat,
                toolCall ? new ModelToolCall[1] : [], [], null, metadata, new("fixture", "fixture", true, 1, "{}", 200, null, null, null), Ignored: ignored));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
