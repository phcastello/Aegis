// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json.Nodes;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Aegis.Application.Tests;

// Real model output of the 2026-12-17 live run (seven stories), adapted to the structural schema: evidence source numbers became sources.
// Each story's feeds are the articles the live run saw, plus the probe's four noise articles, so source numbers match the selector order.
// The selector checks structure only; these tests prove real structurally valid output is accepted and that each structural rule fails when broken.
public sealed class TechnologyNewsRegressionTests
{
    private const string Interests = "IA e hardware";
    private static readonly string ProbeInterests =
        "Novidades de tecnologia: lançamentos de modelos de IA, chips e inferência de IA, execução local, avanços científicos feitos por IA.";
    private static readonly DateTimeOffset AstraNow = Utc(2026, 12, 11, 22, 0);
    private static readonly DateTimeOffset SchanuelNow = Utc(2026, 12, 13, 18, 0);
    private static readonly DateTimeOffset AbcNow = Utc(2026, 12, 12, 18, 0);
    private static readonly DateTimeOffset DeepSeekNow = Utc(2026, 12, 14, 20, 0);
    private static readonly DateTimeOffset NvidiaNow = Utc(2026, 12, 15, 18, 0);
    private static readonly DateTimeOffset TaalasNow = Utc(2026, 8, 6, 23, 0);
    private static readonly DateTimeOffset MicrosoftNow = Utc(2025, 9, 24, 18, 0);

    [Fact]
    public async Task GptAstraRealOutputIsAccepted() => await AssertAcceptedAsync(AstraNow, AstraFeeds(), AstraRaw);

    [Fact]
    public async Task OpenAiSchanuelClaimRealOutputIsAccepted() => await AssertAcceptedAsync(SchanuelNow, SchanuelFeeds(), SchanuelRaw);

    [Fact]
    public async Task OpenAiAbcClaimRealOutputIsAccepted() => await AssertAcceptedAsync(AbcNow, AbcFeeds(), AbcRaw);

    [Fact]
    public async Task DeepSeekReleaseRealOutputIsAccepted() => await AssertAcceptedAsync(DeepSeekNow, DeepSeekFeeds(), DeepSeekRaw);

    [Fact]
    public async Task NvidiaReportRealOutputIsAccepted() => await AssertAcceptedAsync(NvidiaNow, NvidiaFeeds(), NvidiaRaw);

    [Fact]
    public async Task AmdTaalasAgreementRealOutputIsAccepted() => await AssertAcceptedAsync(TaalasNow, TaalasFeeds(), TaalasRaw);

    [Fact]
    public async Task MicrosoftCoolingRealOutputIsAccepted() => await AssertAcceptedAsync(MicrosoftNow, MicrosoftFeeds(), MicrosoftRaw);

    [Fact]
    public async Task AcceptedNoticeCarriesTheLinksOfTheArticlesItCites()
    {
        var batch = await RoundAsync(AstraNow, new Feeds(WithNoise(AstraNow, AstraFeeds())), AstraRaw);
        Assert.Equal(TechnologyNewsSource.StoriesSelected, batch.Round);
        var notice = Assert.Single(batch.Observations);
        var link = Assert.Single(notice.ConfirmedFact!.Links);
        Assert.Equal("https://openai.com/index/introducing-gpt-6-3-astra/", link.Url);
        Assert.Equal("openai", link.OriginGroup);
    }

    [Fact]
    public async Task TwoProposalsWithTheSameFactKeyGiveOneStory()
    {
        var (selection, _) = await LiveRunAsync(AstraNow, AstraFeeds(), Twice(AstraRaw, story => story["materialKey"] = JsonValue.Create("lancamento-alternativo")));
        Assert.Equal("openai_lanca_gpt-6-3-astra", Assert.Single(selection.Stories).FactKey);
    }

    [Fact]
    public async Task AStoryAlreadyNotifiedIsSilentAsAllDuplicates()
    {
        var known = new SentinelKnownFact("openai_lanca_gpt-6-3-astra", "gpt-6-3-astra_lancamento_chatgpt_codex",
            "https://openai.com/index/introducing-gpt-6-3-astra/", AstraNow.AddDays(-1));
        var batch = await RoundAsync(AstraNow, new Feeds(WithNoise(AstraNow, AstraFeeds())), AstraRaw, previous: [known]);
        Assert.Equal("all_duplicates", batch.Round);
        Assert.Empty(batch.Observations);
    }

    [Fact]
    public async Task AStoryWhoseLinkWasAlreadyNotifiedUnderAnotherFactIsSilent()
    {
        var known = new SentinelKnownFact("openai-astra-launch", "launch",
            "https://openai.com/index/introducing-gpt-6-3-astra/", AstraNow.AddDays(-1));
        var batch = await RoundAsync(AstraNow, new Feeds(WithNoise(AstraNow, AstraFeeds())), AstraRaw, previous: [known]);
        Assert.Equal("all_duplicates", batch.Round);
    }

    [Theory]
    [InlineData("factKey", "Chave Inválida", "invalid_keys")]
    [InlineData("materialKey", "", "invalid_keys")]
    [InlineData("title", "AB", "invalid_title")]
    [InlineData("title", "Título com mais de cinquenta e cinco caracteres para testar o limite da regra", "invalid_title")]
    [InlineData("summary", "Veja https://example.test/nota para detalhes.", "invalid_summary")]
    [InlineData("summary", "A **OpenAI** lançou o modelo.", "invalid_summary")]
    [InlineData("summary", "", "invalid_summary")]
    public async Task StructuralFieldRulesRejectTheProposal(string field, string value, string reason) =>
        await AssertRejectedAsync(AstraNow, AstraFeeds(), Edit(AstraRaw, story => story[field] = JsonValue.Create(value)), reason);

    [Theory]
    [InlineData("[7]")]
    [InlineData("[]")]
    [InlineData("[1,2,3,4,5]")]
    public async Task SourcesMustResolveToReceivedArticlesAndAtMostFour(string sources) =>
        await AssertRejectedAsync(AstraNow, AstraFeeds(), Edit(AstraRaw, story => story["sources"] = JsonNode.Parse(sources)), "sources_unresolved");

    [Fact]
    public async Task UnknownFieldsAndAJsonFenceAreTolerated()
    {
        var fenced = "```json\n" + Edit(AstraRaw, story => story["basis"] = JsonValue.Create("independent")) + "\n```";
        var (selection, _) = await LiveRunAsync(AstraNow, AstraFeeds(), fenced);
        Assert.Single(selection.Stories);
    }

    [Fact]
    public async Task InvalidModelOutputKeepsTheCursorSoTheNextRoundAsksAgain()
    {
        const string cursor = "news:v2:previous";
        var batch = await RoundAsync(AstraNow, new Feeds(AstraFeeds()), "não é JSON", cursor: cursor);
        Assert.Equal("model_output_invalid", batch.Round);
        Assert.Equal(cursor, batch.Cursor);
    }

    [Fact]
    public async Task SilentRoundDailyLimitIsTheRecordedOutcome()
    {
        var batch = await RoundAsync(AstraNow, new Feeds(AstraFeeds()), AstraRaw, available: 0);
        Assert.Equal("daily_limit_reached", batch.Round);
    }

    [Fact]
    public async Task SilentRoundFeedsUnavailableIsTheRecordedOutcome()
    {
        var batch = await RoundAsync(AstraNow, new Feeds([], "feeds_unavailable"), Stories());
        Assert.Equal("feeds_unavailable", batch.Round);
    }

    [Fact]
    public async Task SilentRoundNoFreshArticlesIsTheRecordedOutcome()
    {
        var batch = await RoundAsync(AstraNow.AddDays(3), new Feeds(AstraFeeds()), Stories());
        Assert.Equal("no_fresh_articles", batch.Round);
    }

    [Fact]
    public async Task SilentRoundUnchangedSnapshotIsTheRecordedOutcome()
    {
        var feeds = new Feeds(AstraFeeds());
        var first = await RoundAsync(AstraNow, feeds, Stories());
        Assert.Equal("nothing_proposed", first.Round);
        var second = await RoundAsync(AstraNow, feeds, Stories(), cursor: first.Cursor);
        Assert.Equal("unchanged_snapshot", second.Round);
    }

    [Fact]
    public async Task SilentRoundNothingProposedIsTheRecordedOutcome()
    {
        var batch = await RoundAsync(AstraNow, new Feeds(AstraFeeds()), Stories());
        Assert.Equal("nothing_proposed", batch.Round);
    }

    [Fact]
    public async Task SilentRoundAllRejectedIsTheRecordedOutcome()
    {
        var batch = await RoundAsync(AstraNow, new Feeds(AstraFeeds()), Edit(AstraRaw, story => story["title"] = JsonValue.Create("AB")));
        Assert.Equal("all_rejected", batch.Round);
        Assert.Empty(batch.Observations);
    }

    [Fact]
    public async Task SilentRoundAllDuplicatesIsTheRecordedOutcome()
    {
        var known = new SentinelKnownFact("openai_lanca_gpt-6-3-astra", "gpt-6-3-astra_lancamento_chatgpt_codex", null, AstraNow.AddDays(-1));
        var batch = await RoundAsync(AstraNow, new Feeds(AstraFeeds()), AstraRaw, previous: [known]);
        Assert.Equal("all_duplicates", batch.Round);
    }

    [Fact]
    public async Task SilentRoundEvaluationTimeoutKeepsTheCursorSoTheNextRoundAsksAgain()
    {
        using var deadline = new CancellationTokenSource();
        await deadline.CancelAsync();
        var batch = await new TechnologyNewsSource(new Feeds(AstraFeeds()), new TechnologyNewsSelector(new TimeoutModel()), new FixedClock(AstraNow))
            .ReadAsync("news:v2:previous", null, new(Interests, Array.Empty<SentinelKnownFact>(), 2), deadline.Token);
        Assert.Equal("evaluation_timeout", batch.Round);
        Assert.Equal("news:v2:previous", batch.Cursor);
    }

    [Fact]
    public async Task SilentRoundModelFailureIsEvaluationFailedAndKeepsTheCursor()
    {
        var source = new TechnologyNewsSource(new Feeds(AstraFeeds()), new TechnologyNewsSelector(new FailingModel(new HttpRequestException("rate limited"))), new FixedClock(AstraNow));
        var batch = await source.ReadAsync("news:v2:previous", null, new(Interests, Array.Empty<SentinelKnownFact>(), 2), default);
        Assert.Equal("evaluation_failed", batch.Round);
        Assert.Equal("news:v2:previous", batch.Cursor);
    }

    [Fact]
    public async Task SilentRoundFeedReadDeadlineIsEvaluationTimeout()
    {
        using var deadline = new CancellationTokenSource();
        await deadline.CancelAsync();
        var batch = await new TechnologyNewsSource(new BrokenFeeds(new OperationCanceledException()), new TechnologyNewsSelector(new FixtureModel(Stories())), new FixedClock(AstraNow))
            .ReadAsync("news:v2:previous", null, new(Interests, Array.Empty<SentinelKnownFact>(), 2), deadline.Token);
        Assert.Equal("evaluation_timeout", batch.Round);
        Assert.Equal("news:v2:previous", batch.Cursor);
    }

    [Fact]
    public async Task SilentRoundFeedReadErrorIsEvaluationFailed()
    {
        var batch = await new TechnologyNewsSource(new BrokenFeeds(new HttpRequestException("reset")), new TechnologyNewsSelector(new FixtureModel(Stories())), new FixedClock(AstraNow))
            .ReadAsync("news:v2:previous", null, new(Interests, Array.Empty<SentinelKnownFact>(), 2), default);
        Assert.Equal("evaluation_failed", batch.Round);
        Assert.Equal("news:v2:previous", batch.Cursor);
    }


    private static async Task AssertAcceptedAsync(DateTimeOffset now, TechnologyNewsArticle[] story, string raw)
    {
        var expected = JsonNode.Parse(raw)!["stories"]![0]!.AsObject();
        var (selection, log) = await LiveRunAsync(now, story, raw);
        Assert.Null(selection.SilentReason);
        Assert.DoesNotContain("rejected:", log);
        var notice = Assert.Single(selection.Stories);
        Assert.Equal(expected["factKey"]!.GetValue<string>(), notice.FactKey);
        Assert.Equal(expected["materialKey"]!.GetValue<string>(), notice.MaterialKey);
        Assert.Equal(expected["title"]!.GetValue<string>(), notice.Title);
        Assert.Equal(expected["summary"]!.GetValue<string>(), notice.Summary);
        Assert.Equal(expected["sources"]!.AsArray().Select(source => source!.GetValue<int>()).Distinct().Count(), notice.Sources.Count);
    }

    private static async Task AssertRejectedAsync(DateTimeOffset now, TechnologyNewsArticle[] story, string raw, string reason)
    {
        var (selection, log) = await LiveRunAsync(now, story, raw);
        Assert.Empty(selection.Stories);
        Assert.Equal("all_rejected", selection.SilentReason);
        Assert.Contains($"rejected: {reason}.", log);
    }

    private static async Task<(TechnologyNewsSelection Selection, string Log)> LiveRunAsync(DateTimeOffset now,
        TechnologyNewsArticle[] story, string raw)
    {
        var log = new LogCapture();
        var selection = await new TechnologyNewsSelector(new FixtureModel(raw), log)
            .SelectAsync(ProbeInterests, WithNoise(now, story), [], now, 2, default);
        return (selection, log.Text);
    }

    // The probe's four noise articles, appended to a story's feeds with the same dates, URLs and texts as the live run.
    private static TechnologyNewsArticle[] WithNoise(DateTimeOffset now, TechnologyNewsArticle[] story) =>
    [
        .. story,
        Noise(now, 1, "TechCrunch", "regent", "techcrunch.com", "AI startup Lumenly raises $40M Series B to build sales agents", "Lumenly, which sells AI agents for sales teams, raised $40 million led by a growth fund. The company plans to hire engineers."),
        Noise(now, 2, "The Verge", "vox-media", "theverge.com", "The best noise-cancelling headphones to buy right now", "Our updated guide to the best noise-cancelling headphones, from budget picks to premium models."),
        Noise(now, 3, "The Register", "situation-publishing", "theregister.com", "Chip stocks slide as investors weigh AI spending", "Shares of several chipmakers fell on Tuesday as investors questioned the pace of AI data center spending."),
        Noise(now, 4, "Ars Technica", "conde-nast", "arstechnica.com", "Browser maker ships minor update with tab tweaks", "The latest point release adjusts tab grouping and fixes several crashes reported by users."),
    ];

    private static TechnologyNewsArticle Noise(DateTimeOffset now, int index, string publisher, string group, string host,
        string title, string excerpt) => new(publisher, group, $"https://{host}/2026/noise-{index}", now.AddHours(-3 - index), title, excerpt);

    private static string Edit(string raw, Action<JsonObject> change)
    {
        var root = JsonNode.Parse(raw)!.AsObject();
        change(root["stories"]![0]!.AsObject());
        return root.ToJsonString();
    }

    // A second proposal of the same story, changed by change, so the round sees two proposals.
    private static string Twice(string raw, Action<JsonObject> change)
    {
        var root = JsonNode.Parse(raw)!.AsObject();
        var second = root["stories"]![0]!.DeepClone().AsObject();
        change(second);
        root["stories"]!.AsArray().Add(second);
        return root.ToJsonString();
    }

    private static string Stories() => """{"stories":[]}""";

    private static Task<SentinelSourceBatch> RoundAsync(DateTimeOffset now, ITechnologyNewsFeedReader feeds, string content,
        string? cursor = null, int available = 2, IReadOnlyList<SentinelKnownFact>? previous = null) =>
        new TechnologyNewsSource(feeds, new TechnologyNewsSelector(new FixtureModel(content)), new FixedClock(now))
            .ReadAsync(cursor, null, new(Interests, previous ?? Array.Empty<SentinelKnownFact>(), available), default);

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private const string AstraRaw = """{"stories":[{"factKey":"openai_lanca_gpt-6-3-astra","materialKey":"gpt-6-3-astra_lancamento_chatgpt_codex","title":"OpenAI lança o GPT-6.3 Astra","summary":"A OpenAI lançou o GPT-6.3 Astra, seu novo modelo principal, que começa a chegar hoje ao ChatGPT e ao Codex. O modelo entende áudio e vídeo de forma nativa e pode executar uma tarefa em modo persistente por até 24 horas. Isso importa porque amplia o tipo de trabalho que o modelo consegue assumir sem acompanhamento constante.","sources":[2]}]}""";
    private const string SchanuelRaw = """{"stories":[{"factKey":"openai_schanuel_conjecture_proof_claim","materialKey":"openai_claims_schanuel_proof_internal_model","title":"OpenAI diz ter provado a conjectura de Schanuel","summary":"A OpenAI afirma ter provado a conjectura de Schanuel, um problema aberto da matemática. O artigo é assinado só pela empresa e foi produzido por um modelo interno não divulgado. A prova ainda é uma alegação da própria OpenAI.","sources":[6,3]}]}""";
    private const string AbcRaw = """{"stories":[{"factKey":"openai-publica-manuscrito-prova-conjectura-abc","materialKey":"manuscrito-nao-revisado-prova-abc-publicado-github","title":"OpenAI diz ter prova da conjectura abc","summary":"A OpenAI publicou em seu repositório público no GitHub um manuscrito em PDF que afirma provar a conjectura abc. O texto ainda não foi revisado por pares, e a empresa diz que a maioria dos resultados do repositório veio de um modelo interno ainda não lançado. Se a prova se confirmar, seria um avanço científico feito por IA.","sources":[6]}]}""";
    private const string DeepSeekRaw = """{"stories":[{"factKey":"deepseek_v4_1_flash_1214_open_weights_release","materialKey":"model_released_open_weights_computer_use","title":"DeepSeek lança V4.1-Flash com pesos abertos","summary":"A DeepSeek lançou o V4.1-Flash-1214, um modelo com pesos abertos e capacidade de operar um computador por conta própria. Ele está disponível no aplicativo e na API da empresa. Pesos abertos permitem rodar e adaptar o modelo localmente.","sources":[1,4]}]}""";
    private const string NvidiaRaw = """{"stories":[{"factKey":"nvidia-pausa-envio-chips-ia-china","materialKey":"reuters-fontes-anonimas-nvidia-suspende-envios-permitidos","title":"Nvidia teria pausado envio de chips de IA à China","summary":"A Reuters, com fontes anônimas, afirma que a Nvidia suspendeu o envio de alguns chips de IA para a China. Esses chips poderiam ser vendidos pelas regras americanas de exportação. A Nvidia não comentou, então a pausa ainda não foi confirmada pela empresa.","sources":[1,6]}]}""";
    private const string TaalasRaw = """{"stories":[{"factKey":"amd_acquires_taalas","materialKey":"definitive_agreement_announced_subject_to_closing","title":"AMD fecha acordo para comprar a Taalas","summary":"A AMD anunciou um acordo definitivo para comprar a Taalas, startup de chips especializados em inferência de IA. A compra ainda depende de condições de fechamento e aprovações regulatórias. Importa porque reforça a aposta da AMD em silício dedicado para inferência.","sources":[2]}]}""";
    private const string MicrosoftRaw = """{"stories":[{"factKey":"microsoft-microfluidic-chip-cooling","materialKey":"microsoft-announces-microfluidic-cooling-65-percent-temp-reduction","title":"Microsoft diz ter refrigeração por microcanais em chips","summary":"A Microsoft afirma ter desenvolvido uma refrigeração por microfluidos que leva o líquido direto ao silício dos chips de IA. Segundo a empresa, o método refrigera até três vezes melhor que as placas frias convencionais. Ela diz ainda que o aumento máximo de temperatura do silício de uma GPU caiu 65%, e que isso varia conforme o tipo de chip.","sources":[6]}]}""";
    // GPT-6.3 Astra: OpenAI's own launch, plus VentureBeat's report of it.
    private static TechnologyNewsArticle[] AstraFeeds() =>
    [
        new("OpenAI", "openai", "https://openai.com/index/introducing-gpt-6-3-astra/", Utc(2026, 12, 11, 19, 0),
            "Introducing GPT-6.3 Astra",
            "We're introducing GPT-6.3 Astra, our new flagship model for your hardest work. It is rolling out starting today in ChatGPT and Codex.",
            Organization: "OpenAI"),
        new("VentureBeat", "venturebeat",
            "https://venturebeat.com/technology/openai-launches-gpt-6-3-astra-with-native-audio-video-perception-and-24-hour-persistent-mode",
            Utc(2026, 12, 11, 19, 4),
            "OpenAI launches GPT-6.3 Astra with native audio-video perception and 24-hour Persistent mode",
            "OpenAI's new model understands audio and video natively and can run one task in a persistent mode for up to 24 hours."),
    ];


    // OpenAI's claimed Schanuel proof: the OpenAI repository and OfficeChai's report of the paper's abstract.
    private static TechnologyNewsArticle[] SchanuelFeeds() =>
    [
        new("OpenAI", "openai", "https://github.com/openai/math", Utc(2026, 12, 12, 9, 0),
            "OpenAI math repository: results from an unreleased internal model",
            "The vast majority of results were obtained with the same procedure using an unreleased internal OpenAI model.",
            Organization: "OpenAI"),
        new("OfficeChai", "officechai", "https://officechai.com/ai/schanuels-conjecture-openai/", Utc(2026, 12, 13, 12, 0),
            "What Is Schanuel's Conjecture, Which OpenAI Says It Has Proven?",
            "We prove Schanuel's conjecture. The paper is credited only to OpenAI and produced by an unnamed internal model."),
    ];


    // OpenAI's claimed abc proof: the same repository, reported by Let's Data Science.
    private static TechnologyNewsArticle[] AbcFeeds() =>
    [
        new("OpenAI", "openai", "https://github.com/openai/math", Utc(2026, 12, 11, 12, 0),
            "OpenAI math repository: manuscripts from an unreleased model",
            "The vast majority of results were obtained with the same procedure using an unreleased internal OpenAI model.",
            Organization: "OpenAI"),
        new("Let's Data Science", "letsdatascience",
            "https://letsdatascience.com/news/openai-posts-unreviewed-manuscript-claiming-proof-of-abc-con-d93fa8be",
            Utc(2026, 12, 12, 12, 0), "OpenAI posts unreviewed manuscript claiming proof of abc conjecture",
            "OpenAI's public openai/math repository on GitHub now contains a PDF presented as a proof of the abc conjecture."),
    ];


    // DeepSeek release: two editorial outlets, no official feed exists for DeepSeek.
    private static TechnologyNewsArticle[] DeepSeekFeeds() =>
    [
        new("VentureBeat", "venturebeat",
            "https://venturebeat.com/technology/deepseek-v4-1-flash-1214-arrives-as-open-weights-under-mit-license-with-autonomous-desktop-control",
            Utc(2026, 12, 14, 15, 0),
            "DeepSeek V4.1-Flash-1214 arrives as open weights under MIT license with autonomous desktop control",
            "DeepSeek's V4.1-Flash-1214 model is available as open weights and can operate a desktop on its own."),
        new("Let's Data Science", "letsdatascience",
            "https://letsdatascience.com/news/deepseek-releases-v41-flash-1214-with-open-weights-and-compu-e8a3ce5f",
            Utc(2026, 12, 14, 17, 0), "DeepSeek Releases V4.1-Flash-1214 With Open Weights and Computer Use",
            "DeepSeek's new Flash model ships with open weights and better computer use, and it is available in its app and API."),
    ];


    // Nvidia China pause: one Reuters report with anonymous sources, carried by CNBC and TechCrunch.
    private static TechnologyNewsArticle[] NvidiaFeeds() =>
    [
        new("CNBC", "cnbc", "https://www.cnbc.com/2026/12/15/nvidia-halts-china-shipments-of-ai-chips-that-comply-with-us-export-rules-sources-say.html",
            Utc(2026, 12, 15, 5, 26), "Nvidia halts China shipments of several AI chips that meet U.S. export rules: Reuters",
            "Nvidia has told Chinese customers it is suspending shipments of several AI chips that U.S. export controls permit it to sell, according to two people familiar with the matter. Nvidia did not respond immediately to a request for comment."),
        new("TechCrunch", "regent", "https://techcrunch.com/2026/12/15/nvidia-reportedly-pauses-ai-chip-shipments-to-china/",
            Utc(2026, 12, 15, 15, 11), "Nvidia reportedly pauses AI chip shipments to China",
            "Nvidia is pausing shipments of some of its AI chips to China, even though it is technically permitted to sell these chips under current U.S. export-control laws, Reuters reported, citing anonymous sources. Nvidia did not immediately respond to a request for comment."),
    ];


    // AMD acquires Taalas: AMD's release is official; the Register report has only its headline here.
    private static TechnologyNewsArticle[] TaalasFeeds() =>
    [
        new("AMD", "amd", "https://ir.amd.com/news-events/press-releases/detail/1296", Utc(2026, 8, 6, 20, 5),
            "AMD Acquires Taalas to Advance Compute Solutions for Rapidly Growing AI Inference Market",
            "AMD today announced it has reached a definitive agreement to acquire Taalas, a pioneer in specialized AI inference silicon. The acquisition is subject to customary closing conditions and regulatory approvals.",
            Organization: "AMD"),
        new("The Register", "situation-publishing",
            "https://www.theregister.com/systems/2026/08/06/amd-acquires-ai-chip-startup-taalas-to-boost-inference-performance-by-etching-models-into-silicon/5284344",
            Utc(2026, 8, 6, 21, 5),
            "AMD acquires AI chip startup Taalas to boost inference performance by etching models into silicon", ""),
    ];


    // Microsoft microfluidic cooling (2025-09 per URL): Microsoft's own lab tests; the editorial item has no body here.
    private static TechnologyNewsArticle[] MicrosoftFeeds() =>
    [
        new("Microsoft Source", "microsoft-source",
            "https://news.microsoft.com/source/features/innovation/microfluidics-liquid-cooling-ai-chips/", Utc(2025, 9, 24, 9, 0),
            "AI chips are getting hotter. A microfluidics breakthrough goes straight to the silicon to cool up to three times better.",
            "Microfluidics also reduced the maximum temperature rise of the silicon inside a GPU by 65 percent, though this will vary by the type of chip.",
            Organization: "Microsoft"),
        new("Tom's Hardware", "future",
            "https://www.tomshardware.com/pc-components/liquid-cooling/microsoft-develops-breakthrough-chip-cooling-method-microfluidic-channels-can-cut-peak-temps-by-up-to-65-percent-outperform-conventional-cold-plates-by-up-to-3x",
            Utc(2025, 9, 24, 12, 0),
            "Microsoft develops breakthrough chip cooling method — microfluidic channels can cut peak temps by up to 65%, outperform conventional cold plates by up to 3x",
            ""),
    ];


    private sealed class Feeds(IReadOnlyList<TechnologyNewsArticle> articles, string? failure = null) : ITechnologyNewsFeedReader
    {
        public async Task<IReadOnlyList<TechnologyNewsArticle>> ReadAsync(DateTimeOffset now, CancellationToken ct)
        {
            if (failure is not null) throw new SentinelSourceException(failure);
            return articles;
        }
    }

    private sealed class BrokenFeeds(Exception error) : ITechnologyNewsFeedReader
    {
        public Task<IReadOnlyList<TechnologyNewsArticle>> ReadAsync(DateTimeOffset now, CancellationToken ct) => throw error;
    }

    private sealed class FailingModel(Exception error) : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) => throw error;

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FixtureModel(string content) : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelToolResponse(content, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TimeoutModel : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException(cancellationToken);

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    // Captures the selector's log lines, where each rejection reason code appears.
    private sealed class LogCapture : ILogger<TechnologyNewsSelector>
    {
        private readonly List<string> lines = [];

        public string Text => string.Join('\n', lines);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception));
    }
}

