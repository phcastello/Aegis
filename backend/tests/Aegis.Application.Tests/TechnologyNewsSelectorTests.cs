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
    private const string IndependentAgreement = "AMD agreed to buy Taalas, a designer of model-specific inference chips.";
    private const string StorySummary = "A AMD fechou um acordo para comprar a Taalas. A empresa fabrica chips dedicados para executar modelos de IA.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task SelectsTheSameDealStageFromTwoOriginsAndKeepsBoundLinks()
    {
        var articles = AnnouncementArticles();
        var model = new FixtureModel(Agreement());
        var selector = new TechnologyNewsSelector(model);

        var selection = await selector.SelectAsync("IA local e hardware. Interesse privado de teste.", articles, [], Now, 2, default);

        var story = Assert.Single(selection);
        Assert.Equal("amd-taalas", story.FactKey);
        Assert.Equal("agreement", story.MaterialKey);
        Assert.Equal(StorySummary, story.Summary);
        Assert.Equal(articles[0].PublishedAt, story.ObservedAt);
        Assert.Equal(articles.Select(article => article.Url), story.Sources.Select(article => article.Url));
        var request = Assert.IsType<ModelToolRequest>(model.Request);
        Assert.Empty(request.Tools);
        Assert.Null(request.NativeSearchActionBudget);
        Assert.Equal(1, request.MaxIterations);
        Assert.Contains("sentinel_news_evidence_redacted", JsonSerializer.Serialize(request.Request.AuditInputItems));
        Assert.DoesNotContain("privado", JsonSerializer.Serialize(request.Request.AuditInputItems));
        Assert.DoesNotContain(articles[0].Url, JsonSerializer.Serialize(request.Request.AuditInputItems));
    }

    [Fact]
    public async Task TwoMirrorsOrOldReportsCannotStartTheModel()
    {
        var first = Article("same-owner", "publisher.example", "AMD signs agreement", Announced, 1);
        var alias = Article("same-owner", "newsroom.example", "AMD announces agreement", IndependentAgreement, 2);
        var old = Article("independent-editorial", "tech.example", "Different reporting", IndependentAgreement, 49);
        var future = old with { PublishedAt = Now.AddMinutes(1) };
        var model = new FixtureModel(Agreement());

        Assert.Empty(await new TechnologyNewsSelector(model).SelectAsync("IA", [first, alias, old, future], [], Now, 2, default));
        Assert.Null(model.Request);
    }

    [Fact]
    public async Task TheSameWireCreditCannotCorroborateItselfAcrossDomains()
    {
        var articles = AnnouncementArticles();
        articles[0] = articles[0] with { Attribution = "Reuters" };
        articles[1] = articles[1] with { Attribution = "Published via Reuters" };

        Assert.Empty(await SelectAsync(new FixtureModel(Agreement()), articles));
    }

    [Fact]
    public async Task MatchingHeadlinesCannotCountAsTwoIndependentArticles()
    {
        var articles = AnnouncementArticles();
        articles[1] = articles[1] with { Title = articles[0].Title };

        Assert.Empty(await SelectAsync(new FixtureModel(Agreement()), articles));
    }

    [Fact]
    public async Task MatchingEvidenceCannotConfirmItselfThroughDifferentHeadlines()
    {
        var articles = AnnouncementArticles();
        articles[1] = articles[1] with { Excerpt = Announced };
        var repeated = Agreement() with { Evidence = [new(1, Announced), new(2, Announced)] };

        Assert.Empty(await SelectAsync(new FixtureModel(repeated), articles));
    }

    [Fact]
    public async Task TwoAgreementArticlesCannotConfirmACompletedAcquisition()
    {
        var falseClosing = Agreement() with
        {
            Summary = "A AMD comprou a Taalas. A empresa fabrica chips dedicados para modelos de IA.",
            MaterialKey = "completed"
        };
        Assert.Empty(await SelectAsync(new FixtureModel(falseClosing), AnnouncementArticles()));
    }

    [Fact]
    public async Task AttributedEvidenceMustBeLiteralAndBelongToTheSelectedArticle()
    {
        var falseQuote = Agreement() with { Evidence = [new(1, IndependentAgreement), new(2, IndependentAgreement)] };

        Assert.Empty(await SelectAsync(new FixtureModel(falseQuote), AnnouncementArticles()));
    }

    [Fact]
    public async Task QuotesAboutTwoUnrelatedDevelopmentsCannotBeJoinedUsingABroadCategory()
    {
        const string unrelated = "The accelerator chip uses a dedicated compiler for local inference.";
        var articles = AnnouncementArticles();
        articles[1] = articles[1] with { Excerpt = unrelated };
        var choice = Agreement() with { Evidence = [new(1, Announced), new(2, unrelated)] };

        Assert.Empty(await SelectAsync(new FixtureModel(choice), articles));
    }

    [Fact]
    public async Task SuppressesTheKnownStateAndKeepsAnIndependentlyConfirmedMaterialChange()
    {
        var previous = new SentinelKnownFact("amd-taalas", "agreement", "https://publisher.example/article", Now.AddDays(-1));
        var stale = new FixtureModel(Agreement(), Agreement() with { FactKey = "duplicate-label" });
        Assert.Empty(await SelectAsync(stale, AnnouncementArticles(), [previous]));

        const string closing = "AMD completed its acquisition of Taalas.";
        const string independent = "The acquisition was completed, as confirmed in separate interviews with AMD and Taalas.";
        var articles = AnnouncementArticles();
        articles[0] = articles[0] with { Excerpt = closing };
        articles[1] = articles[1] with { Excerpt = independent };
        var changed = Agreement() with
        {
            MaterialKey = "completed",
            Title = "AMD conclui compra da Taalas",
            Summary = "A AMD fechou a aquisição da Taalas. A empresa desenvolve chips dedicados para executar modelos de IA.",
            Evidence = [new(1, closing), new(2, independent)]
        };
        Assert.Equal("completed", Assert.Single(await SelectAsync(new FixtureModel(changed), articles, [previous])).MaterialKey);
    }

    [Theory]
    [InlineData("US$ 0,50 por milhão de tokens de entrada", true)]
    [InlineData("US$ 0,50 por milhão de tokens de saída", false)]
    [InlineData("US$ 0,50", false)]
    [InlineData("R$ 0,50 por milhão de tokens de entrada", false)]
    [InlineData("US$ 0,50 por mil tokens de entrada", false)]
    [InlineData("US$ 99 por milhão de tokens de entrada", false)]
    public async Task AiLaunchPricesMustMatchTheNumberCurrencyAndBillableUnit(string price, bool expected)
    {
        const string launch = "Aster released its Aster One text model for developers today.";
        const string test = "We tested public access to Aster One, a new text model in the same class as Cedar Tiny.";
        const string priceQuote = "Pricing: USD 0.50 per million input tokens and USD 2.00 per million output tokens.";
        var articles = new[]
        {
            Article("maker", "maker.example", "Aster One now publicly available", launch + " " + priceQuote, 1),
            Article("independent", "editorial.example", "The new developer model in practice", test, 2)
        };
        var priceStatement = $"O preço informado é {price}.";
        const string peer = "O Aster One é da mesma categoria do Cedar Tiny.";
        var result = new Choice("aster-one", "public-launch", "Aster lança um modelo de texto",
            $"O modelo Aster One já está disponível para desenvolvedores. {priceStatement} {peer}",
            ["Aster One"], [new(1, launch), new(2, test)], [new(1, priceStatement, priceQuote), new(2, peer, test)]);

        var stories = await SelectAsync(new FixtureModel(result), articles);

        if (expected) Assert.Equal(result.Summary, Assert.Single(stories).Summary);
        else Assert.Empty(stories);
    }

    [Fact]
    public async Task KeepsMaterialFactsOutOfParenthesesThatSpeechWouldSkip()
    {
        var selection = Agreement() with { Summary = "A AMD fez um acordo com a Taalas. A empresa fabrica chips com modelos de IA (pesos no silício)." };

        Assert.Empty(await SelectAsync(new FixtureModel(selection), AnnouncementArticles()));
    }

    [Fact]
    public async Task MaximumOnlyPublishesTheBestValidatedChoiceAndAllowsSilence()
    {
        const string launch = "Quasar released a new edge inference accelerator commercially.";
        const string peer = "The new accelerator from Quasar is now being sold for local inference.";
        var articles = AnnouncementArticles().Concat(new[]
        {
            Article("quasar", "quasar.example", "Quasar sells a new accelerator", launch, 3),
            Article("chip-reviewer", "reviews.example", "Local hardware becomes available", peer, 4)
        }).ToArray();
        var lessRelevant = new Choice("quasar-accelerator", "available", "Quasar lança acelerador local",
            "A Quasar começou a vender seu acelerador para inferência local. A máquina executa modelos no próprio equipamento.",
            ["Quasar"], [new(3, launch), new(4, peer)], []);

        var selection = await new TechnologyNewsSelector(new FixtureModel(Agreement(), lessRelevant))
            .SelectAsync("IA e hardware", articles, [], Now, 1, default);

        Assert.Equal("amd-taalas", Assert.Single(selection).FactKey);
        Assert.Empty(await SelectAsync(new FixtureModel(), articles));
    }

    private static Task<IReadOnlyList<TechnologyNewsStory>> SelectAsync(FixtureModel model, TechnologyNewsArticle[] articles,
        IReadOnlyList<SentinelKnownFact>? previous = null) =>
        new TechnologyNewsSelector(model).SelectAsync("IA e hardware", articles, previous ?? [], Now, 2, default);

    private static TechnologyNewsArticle[] AnnouncementArticles() =>
    [
        Article("company", "publisher.example", "AMD announces agreement for Taalas", Announced, 1),
        Article("independent-editorial", "tech.example", "Model-specific AI chip company gets a buyer", IndependentAgreement, 2)
    ];

    private static TechnologyNewsArticle Article(string origin, string host, string title, string excerpt, int hoursOld) =>
        new(origin, origin, $"https://{host}/article", Now.AddHours(-hoursOld), title, excerpt);

    private static Choice Agreement() => new("amd-taalas", "agreement", "AMD anuncia acordo pela Taalas",
        StorySummary, ["AMD", "Taalas"], [new(1, Announced), new(2, IndependentAgreement)], []);

    private sealed record Choice(string FactKey, string MaterialKey, string Title, string Summary,
        string[] Anchors, Evidence[] Evidence, Detail[] Details);
    private sealed record Evidence(int Source, string Quote);
    private sealed record Detail(int Source, string Statement, string Quote);

    private sealed class FixtureModel(params Choice[] choices) : IAegisModelClient
    {
        public ModelToolRequest? Request { get; private set; }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            var text = JsonSerializer.Serialize(new { stories = choices }, Json);
            return Task.FromResult(new ModelToolResponse(text, "fixture", "fixture", ModelPurpose.Chat,
                [], [], null, null, new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
