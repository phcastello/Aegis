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
    private const string ChipExplanation = "A startup fabrica chips feitos sob medida para rodar cada modelo de inteligência artificial.";
    private const string DealAnnouncement = "A AMD fez um acordo para comprar a Taalas.";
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
        Assert.Equal(DealAnnouncement + " " + ChipExplanation, story.Summary);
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
    public async Task OneLiteralPassageCanSupportBothTheMechanismAndItsConsequence()
    {
        const string passage = "Taalas designs a different chip for each model so the chip can generate answers " +
            "without fetching the model from a separate memory. The catch is that exchanging the model " +
            "would also require replacing the chip, because the chip has the model built into its silicon.";
        var articles = AnnouncementArticles();
        articles[1] = articles[1] with { Excerpt = IndependentAgreement + " " + passage };
        var choice = Agreement() with { Details = [new(2, ChipExplanation, passage)] };
        Assert.True(passage.Length > 240);
        Assert.Single(await SelectAsync(new FixtureModel(choice), articles));
        Assert.Empty(await SelectAsync(new FixtureModel(choice with {
            Details = [new(2, ChipExplanation, passage + " This claim was added afterwards.")]
        }), articles));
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
            Summary = ["A AMD comprou a Taalas.", ChipExplanation],
            MaterialKey = "completed"
        };
        Assert.Empty(await SelectAsync(new FixtureModel(falseClosing), AnnouncementArticles()));
    }

    [Fact]
    public async Task TheSpokenStoryExplainsTheChipWithEvidenceAndStandsAloneWithoutItsHeadline()
    {
        const string launch = "Taalas introduced the HC1, a chip with a language model built into its silicon.";
        const string review = "We tried Taalas HC1: a fixed model on the chip generates text quickly.";
        const string effect = "O modelo fica gravado no próprio chip e gera respostas rapidamente.";
        var articles = new[]
        {
            Article("maker", "maker.example", "New silicon from Taalas", launch, 1),
            Article("review", "review.example", "Testing an unusual design", review, 2)
        };
        const string lead = "A Taalas apresentou o HC1, um chip feito para rodar um modelo de inteligência artificial.";
        var story = new Choice("taalas-hc1", "launch", "Taalas apresenta o HC1", [lead, effect],
            ["Taalas", "HC1"], [new(1, launch), new(2, review)], [new(2, effect, review)]);
        Assert.Equal(lead + " " + effect, Assert.Single(await SelectAsync(new FixtureModel(story), articles)).Summary);

        var headlineOnly = story with { Summary = ["A empresa apresentou um novo produto.", effect] };
        var missingEvidence = story with { Details = [] };
        var unsupportedAgreement = story with { Summary = ["A AMD fez um acordo para comprar a Taalas, criadora do HC1.", effect] };
        var unsupportedAcquisition = story with { Summary = ["A AMD adquiriu a Taalas, que desenvolveu o HC1.", effect] };
        var extraDemo = story with { Summary = [lead, effect, "Há uma demonstração online."] };
        var demoAfterEffect = story with { Summary = [lead, effect + " Um chatbot online permite experimentá-lo."] };
        foreach (var invalid in new[] { headlineOnly, missingEvidence, unsupportedAgreement, unsupportedAcquisition, extraDemo, demoAfterEffect })
            Assert.Empty(await SelectAsync(new FixtureModel(invalid), articles));
    }

    [Fact]
    public async Task SpokenLeadReplacesTheVisualLeadAndKeepsTheSupportedExplanation()
    {
        const string announcement = "Taalas presented the HC1, a chip that runs a language model built into its silicon.";
        const string independent = "We tested Taalas HC1. Its model is fixed in the circuitry; switching models means changing the chip.";
        var articles = new[]
        {
            Article("maker", "maker.example", "Taalas introduces HC1", announcement, 1),
            Article("review", "review.example", "A fixed model inside a chip", independent, 2)
        };
        const string visual = "A Taalas apresentou o HC1, um chip para inteligência artificial.";
        const string opening = "Saiu um anúncio sobre o HC1. A Taalas apresentou o chip para inteligência artificial.";
        const string mechanism = "O modelo que escreve as respostas já vem gravado no próprio circuito.";
        const string limit = "Para trocar de modelo, é preciso trocar o chip.";
        var choice = new Choice("taalas-hc1", "announced", "Taalas apresenta o HC1", [visual, mechanism, limit],
            ["Taalas", "HC1"], [new(1, announcement), new(2, independent)],
            [new(1, mechanism, announcement), new(2, limit, independent)], opening);

        var story = Assert.Single(await SelectAsync(new FixtureModel(choice), articles));
        Assert.Equal($"{visual} {mechanism} {limit}", story.Summary);
        Assert.Equal($"{opening} {mechanism} {limit}", story.SpeechText);
        var alternative = choice with { SpokenLead = "A Taalas apresentou o HC1 para executar um modelo de linguagem." };
        Assert.StartsWith(alternative.SpokenLead!, Assert.Single(await SelectAsync(new FixtureModel(alternative), articles)).SpeechText);
        var excited = choice with { SpokenLead = "Olha o que a Taalas fez com o HC1!" };
        Assert.Equal(story.Summary, Assert.Single(await SelectAsync(new FixtureModel(excited), articles)).SpeechText);

        foreach (var invalid in new[] {
            choice with { SpokenLead = "A AMD comprou a Taalas e ficou com o HC1." },
            choice with { SpokenLead = "A Taalas apresentou o HC1 em 25 países." },
            choice with { SpokenLead = choice.Title + ": " + opening },
            choice with { SpokenLead = "Tem uma coisa que você vai gostar." },
            choice with { SpokenLead = opening + " " + string.Join(' ', Enumerable.Repeat("e", 20)) },
            choice with { Details = [new(2, limit, independent)] },
        })
            Assert.Empty(await SelectAsync(new FixtureModel(invalid), articles));
    }

    [Fact]
    public async Task TwoVerifiedExcerptsCanSupportDifferentPartsOfOneSpokenSentence()
    {
        const string announcement = "Taalas presented the HC1 chip. The HC1 runs only the model built into the chip.";
        const string independent = "We tested the Taalas HC1 chip. The chatbot responded instantly in our test.";
        var articles = new[] {
            Article("maker", "maker.example", "Taalas presents HC1", announcement, 1),
            Article("review", "review.example", "Trying a fixed model", independent, 2)
        };
        const string lead = "A Taalas apresentou o HC1, um chip com um modelo de IA gravado nele.";
        const string effect = "As respostas chegaram depressa no teste, mas o HC1 só roda o modelo que vem nele.";
        var choice = new Choice("taalas-hc1", "announced", "Taalas apresenta HC1", [lead, effect],
            ["HC1"], [new(1, "Taalas presented the HC1 chip"), new(2, "We tested the Taalas HC1 chip")],
            [new(1, effect, "The HC1 runs only the model built into the chip"),
             new(2, effect, "The chatbot responded instantly in our test")], "Saiu um teste do HC1, o chip da Taalas.");
        Assert.Single(await SelectAsync(new FixtureModel(choice), articles));
        var unsupported = effect.Replace("depressa", "em 32 segundos");
        Assert.Empty(await SelectAsync(new FixtureModel(choice with { Summary = [lead, unsupported],
            Details = choice.Details!.Select(d => d with { Statement = unsupported }).ToArray() }), articles));
    }

    [Fact]
    public async Task AttributedEvidenceMustBeLiteralAndBelongToTheSelectedArticle()
    {
        var falseQuote = Agreement() with { Evidence = [new(1, IndependentAgreement), new(2, IndependentAgreement)] };

        Assert.Empty(await SelectAsync(new FixtureModel(falseQuote), AnnouncementArticles()));
    }

    [Fact]
    public async Task EvidenceCannotJoinSeparateFeedPassagesIntoOneQuotation()
    {
        const string stitched = "AMD agreed to buy … a chip designer called Taalas.";
        var articles = AnnouncementArticles();
        articles[0] = articles[0] with { Excerpt = stitched };
        var choice = Agreement() with { Evidence = [new(1, stitched), new(2, IndependentAgreement)] };

        Assert.Empty(await SelectAsync(new FixtureModel(choice), articles));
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
        const string technology = "Taalas designs custom chips dedicated to running individual AI models.";
        var articles = AnnouncementArticles();
        articles[0] = articles[0] with { Excerpt = closing };
        articles[1] = articles[1] with { Excerpt = independent + " " + technology };
        var changed = Agreement() with
        {
            MaterialKey = "completed",
            Title = "AMD conclui compra da Taalas",
            Summary = ["A AMD fechou a aquisição da Taalas.", ChipExplanation],
            Evidence = [new(1, closing), new(2, independent)],
            Details = [new(2, ChipExplanation, technology)]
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
        var priceStatement = $"O preço informado é {price}";
        const string peer = "o Aster One é da mesma categoria do Cedar Tiny.";
        var result = new Choice("aster-one", "public-launch", "Aster lança um modelo de texto",
            ["O modelo Aster One já está disponível para desenvolvedores.", $"{priceStatement}, e {peer}"],
            ["Aster One"], [new(1, launch), new(2, test)], [new(1, priceStatement, priceQuote), new(2, peer, test)]);

        var stories = await SelectAsync(new FixtureModel(result), articles);

        if (!expected)
        {
            Assert.Empty(stories);
            return;
        }
        Assert.Equal(string.Join(' ', result.Summary), Assert.Single(stories).Summary);
        var changedSpokenUnit = result with
        {
            SpokenLead = "O Aster One chegou e custa US$ 0,50 por milhão de tokens de saída."
        };
        Assert.Empty(await SelectAsync(new FixtureModel(changedSpokenUnit), articles));
    }

    [Fact]
    public async Task KeepsMaterialFactsOutOfParenthesesThatSpeechWouldSkip()
    {
        var selection = Agreement() with { Summary = [DealAnnouncement + " (Aquisição.)", ChipExplanation] };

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
        const string quasarExplanation = "A máquina executa modelos no próprio equipamento.";
        var lessRelevant = new Choice("quasar-accelerator", "available", "Quasar lança acelerador local",
            ["A Quasar começou a vender seu chip de IA.", quasarExplanation],
            ["Quasar"], [new(3, launch), new(4, peer)], [new(4, quasarExplanation, peer)]);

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
        [DealAnnouncement, ChipExplanation], ["AMD", "Taalas"], [new(1, Announced), new(2, IndependentAgreement)],
        [new(2, ChipExplanation, IndependentAgreement)]);

    private sealed record Choice(string FactKey, string MaterialKey, string Title, string[] Summary,
        string[] Anchors, Evidence[] Evidence, Detail[] Details, string? SpokenLead = null);
    private sealed record Evidence(int Source, string Quote);
    private sealed record Detail(int Source, string Statement, string Quote);

    private sealed class FixtureModel(params Choice[] choices) : IAegisModelClient
    {
        public ModelToolRequest? Request { get; private set; }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            var text = JsonSerializer.Serialize(new { stories = choices.Select(choice => new
            {
                choice.FactKey, choice.MaterialKey, choice.Title, choice.Summary, choice.Anchors, choice.Evidence, choice.Details,
                spokenLead = choice.SpokenLead ?? choice.Summary[0]
            }) }, Json);
            return Task.FromResult(new ModelToolResponse(text, "fixture", "fixture", ModelPurpose.Chat,
                [], [], null, null, new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
