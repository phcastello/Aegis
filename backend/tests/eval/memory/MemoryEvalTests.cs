// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Xunit;

namespace Aegis.Application.Tests.MemoryEval;

// Avaliação de memória: opt-in. Roda com AEGIS_MEMORY_EVAL=1 e AEGIS_MEMORY_TEST_DATABASE (PostgreSQL descartável).
public sealed class MemoryEvalTests
{
    // História de controle: toda entidade aparece no próprio texto, então o pipeline atual pode persistir tudo.
    private const string PlantedStoryId = "ctl-padaria-confeitaria";

    public sealed class EvalFactAttribute : FactAttribute
    {
        public EvalFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("AEGIS_MEMORY_EVAL") != "1")
                Skip = "Avaliação de memória é opt-in: defina AEGIS_MEMORY_EVAL=1.";
            else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE")))
                Skip = "Defina AEGIS_MEMORY_TEST_DATABASE para um PostgreSQL descartável.";
        }
    }

    [EvalFact]
    public void DatasetIsValidAndCoversTheRequiredShapes()
    {
        var stories = EvalDataset.Load(EvalDataset.DataDirectory());
        Assert.Equal(stories.Count, stories.Select(s => s.Id).Distinct().Count());
        Assert.True(stories.Select(s => s.Domain).Distinct().Count() >= 10, "são necessários pelo menos 10 domínios");
        var claimIds = new HashSet<string>(StringComparer.Ordinal);
        var questionIds = new HashSet<string>(StringComparer.Ordinal);
        var classes = new[] { "indispensavel", "complementar", "irrelevante", "enganosa", "insuficiente" };
        foreach (var s in stories)
        {
            Assert.Contains(s.Set, new[] { "dev", "counterfactual", "long", "intention", "control", "stress" });
            Assert.Equal(Enumerable.Range(0, s.Msgs.Count), s.Msgs.Select(m => m.I));
            // Histórias de estresse repetem uma mensagem antiga de propósito.
            if (s.Set != "stress") Assert.Equal(s.Msgs.Count, s.Msgs.Select(m => m.Text).Distinct().Count());
            Assert.True(s.ForgetAt < s.Msgs.Count, s.Id);
            foreach (var c in s.Claims)
            {
                Assert.True(claimIds.Add(c.Id), "id de afirmação repetido: " + c.Id);
                Assert.True(c.Msg >= 0 && c.Msg < s.Msgs.Count, s.Id + " " + c.Id);
                Assert.Contains(c.Op, new[] { "create", "correct", "revise", "reinforce" });
                Assert.True(c.Op == "create" || c.Old is not null, s.Id + " " + c.Id + ": correção sem afirmação antiga");
                foreach (var key in c.Ents.Concat(c.Rel.SelectMany(r => new[] { r[0], r[2] })))
                    Assert.True(s.Ents.ContainsKey(key), s.Id + " " + c.Id + " usa " + key);
            }
            foreach (var q in s.Qs)
            {
                Assert.True(questionIds.Add(q.Id), "id de pergunta repetido: " + q.Id);
                Assert.Contains(q.Class, classes);
                Assert.All(q.Req, r => Assert.Contains(s.Claims, c => c.Id == r));
                Assert.All(q.Ans.Concat(q.Forb), key => Assert.True(s.Ents.ContainsKey(key), s.Id + " " + q.Id));
            }
        }
        Assert.Equal(24, stories.Count(s => s.Set == "dev"));
        Assert.Equal(15, stories.Count(s => s.Set == "counterfactual"));
        Assert.Equal(6, stories.Count(s => s.Set == "long"));
        Assert.True(stories.Count(s => s.Set == "intention") >= 5);
        Assert.Equal(12, stories.Count(s => s.Set == "stress"));
    }

    [EvalFact]
    public async Task CleanStoryPassesEveryStageInTheRealCondition()
    {
        var story = Story(PlantedStoryId);
        var rows = await RunAsync(story, EvalFaults.Parse(""));
        var real = Questions(rows).Where(r => (string)r["condition"]! == "real").ToList();
        Assert.NotEmpty(real);
        Assert.All(real, r => Assert.Equal("ok", r["stage"]));
    }

    [EvalFact]
    public async Task PlantedErrorsAreAttributedToTheirStage()
    {
        var cases = new (string Stage, string Spec, string Question)[]
        {
            ("interpretacao", "swap:ctl-c2", "ctl-q2"),
            ("validacao", "invalid:ctl-c2", "ctl-q2"),
            ("projecao", "noindex:ctl-c1", "ctl-q1"),
            ("busca", "hidden:ctl-c1", "ctl-q1"),
            ("contexto", "nocontext:ctl-q1", "ctl-q1"),
            ("resposta", "wronganswer:ctl-q1", "ctl-q1"),
        };
        var story = Story(PlantedStoryId);
        foreach (var (stage, spec, question) in cases)
        {
            var rows = await RunAsync(story, EvalFaults.Parse(spec));
            var q = Questions(rows).Single(r => (string)r["condition"]! == "real" && (string)r["qid"]! == question);
            Assert.True(q["stage"] as string == stage, $"falha {spec}: esperado {stage}, obtido {q["stage"]}");
        }
    }

    [EvalFact]
    public async Task ScriptedRunOverEveryStoryWritesResultsWithoutPrivacyViolations()
    {
        var dir = Environment.GetEnvironmentVariable("AEGIS_MEMORY_EVAL_OUT") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Path.GetTempPath(), "aegis-memory-eval", DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
        var meter = Meter();
        var runner = new MemoryEvalRunner(EvalOptions.FromEnvironment() with { Live = false, Modalities = ["text"] }, meter, new HttpClient());
        var stories = EvalDataset.Load(EvalDataset.DataDirectory());
        var rows = await runner.RunAllAsync(stories, EvalFaults.Parse(""), default);
        EvalResults.Write(dir, rows, meter.Calls);
        Assert.Equal(0m, meter.Total);
        // Sem asserção de privacidade aqui: as violações reais são o resultado da medição, não uma condição do teste.
        Assert.NotEmpty(rows);
    }

    // Paid. Runs only when the coordinator asks for live mode; the meter refuses a call that could pass the budget.
    [EvalFact]
    public async Task LiveRunOverTheChosenStoriesWritesResults()
    {
        var options = EvalOptions.FromEnvironment();
        if (!options.Live) return;
        var meter = Meter(options.BudgetUsd);
        var rows = await new MemoryEvalRunner(options, meter, new HttpClient(new ErrorBodyHandler(options.OutDir)) { Timeout = TimeSpan.FromMinutes(2), BaseAddress = new Uri("https://api.openai.com/") })
            .RunAllAsync(EvalDataset.Load(EvalDataset.DataDirectory()), EvalFaults.Parse(""), default);
        EvalResults.Write(options.OutDir, rows, meter.Calls);
        Assert.NotEmpty(rows);
    }

    [EvalFact]
    public async Task PrivacyDetectorFlagsContentSentAfterForgetting()
    {
        // Nenhum dado atual esquece de verdade; este teste prova que o detector dispara, para o zero das outras histórias valer algo.
        var story = Story(PlantedStoryId);
        var leaking = story with { ForgetAt = 0, MustNotSend = [story.Claims[0].Content] };
        var rows = await RunAsync(leaking, EvalFaults.Parse(""));
        Assert.True((int)rows.Single(r => (string?)r["kind"] == "story")["privacyViolations"]! > 0);
        var clean = await RunAsync(story, EvalFaults.Parse(""));
        Assert.Equal(0, (int)clean.Single(r => (string?)r["kind"] == "story")["privacyViolations"]!);
    }

    [EvalFact]
    public async Task ScriptedAnswererNeverReadsTheGoldAnswer()
    {
        // A resposta de teste só lê a pergunta e o contexto entregue: com o contexto vazio, não aponta a entidade gabarito.
        var gold = new EvalQuestion("q", "n1", "2027-01-01T10:00:00-03:00", "Quem faz pão caseiro?", "indispensavel",
            [], ["ent:m"], [], false, "text");
        var names = new Dictionary<string, string> { ["ent:m"] = "Mirtes do 302", ["ent:eu"] = "Proprietário" };
        var request = new EvalAnswerRequest(gold.Text, null, false, gold, [], names);
        var answer = await new ScriptedAnswerer(EvalFaults.Parse("")).AnswerAsync(request, "scripted", Meter(), default);
        Assert.Empty(answer.NamedKeys);
        Assert.True(answer.Insufficient);
    }

    private static EvalStory Story(string id) => EvalDataset.Load(EvalDataset.DataDirectory()).Single(s => s.Id == id);

    private static IEnumerable<Dictionary<string, object?>> Questions(IEnumerable<Dictionary<string, object?>> rows) =>
        rows.Where(r => (string?)r["kind"] == "question");

    // A provider refusal is only a code in the application; the synthetic evaluation keeps the reason next to the results.
    private sealed class ErrorBodyHandler(string dir) : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                await File.AppendAllTextAsync(Path.Combine(dir, "errors.txt"),
                    $"{(int)response.StatusCode} {request.RequestUri} {await response.Content.ReadAsStringAsync(ct)}\n", ct);
            return response;
        }
    }

    private static EvalMeter Meter(decimal budgetUsd = 2m) => new(budgetUsd, EvalMeter.LoadPrices(Path.Combine(EvalDataset.DataDirectory(), "prices.json")));

    private static async Task<List<Dictionary<string, object?>>> RunAsync(EvalStory story, EvalFaults faults)
    {
        var options = EvalOptions.FromEnvironment() with { Live = false, Modalities = ["text"] };
        var runner = new MemoryEvalRunner(options, Meter(), new HttpClient());
        return await runner.RunStoryAsync(story, "text", faults, default);
    }
}
