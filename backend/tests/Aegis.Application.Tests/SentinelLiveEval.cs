// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Sentinels;
using Aegis.Application.Tools;
using Aegis.Infrastructure;
using Aegis.Infrastructure.Sentinels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

// Temporary diagnostic, never committed: runs each synthetic Sentinel case through the production evaluator path with the real model.
// Tasks: web_search is stripped; web_fetch stays, fails on the fictional .test hosts at the provider, which opens the
// production page-reader fallback that serves the fixed page texts. Every non-Anthropic host is refused locally.
public sealed class SentinelLiveEval
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-18T10:00:00-03:00", CultureInfo.InvariantCulture);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static int stripped;

    private sealed class TaskSafeHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.Host != "api.anthropic.com")
                throw new InvalidOperationException("probe blocks every host except api.anthropic.com in task mode");
            if (request.Content is { } content)
            {
                var body = JsonNode.Parse(await content.ReadAsStringAsync(ct));
                if (body?["tools"] is JsonArray tools)
                    for (var i = tools.Count - 1; i >= 0; i--)
                        if (tools[i]?["type"]?.GetValue<string>() is { } type && type.StartsWith("web_search"))
                        { tools.RemoveAt(i); Interlocked.Increment(ref stripped); }
                request.Content = new StringContent(body!.ToJsonString(), Encoding.UTF8, "application/json");
            }
            return await base.SendAsync(request, ct);
        }
    }

    private sealed class FixedContext(IReadOnlyList<SentinelContextItem> items) : ISentinelPersonalContext
    {
        public Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now, CancellationToken ct, bool memoryOnly = false) =>
            Task.FromResult<IReadOnlyList<SentinelContextItem>>([.. items, .. Noise]);
        private static readonly SentinelContextItem[] Noise = new[] { "Zoraide coleciona selos. (contado em 2026-03-02)", "O proprietário prefere café sem açúcar. (contado em 2026-05-11)", "Baltazar mudou de bairro em agosto. (contado em 2026-08-20)", "O proprietário quer trocar a estante da sala. (planejado; contado em 2026-07-01)", "Firmina toca violão no coral. (contado em 2026-09-09)", "O proprietário pintou o portão em abril. (contado em 2026-04-15)", "Eliseu recomendou um filme antigo. (relatado por Eliseu; contado em 2026-10-30)", "O proprietário caminha na praça aos domingos. (contado em 2026-06-06)" }.Select(t => new SentinelContextItem("memory", t, new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(-3)))).ToArray();
    }

    private sealed class FixedLessons(IReadOnlyList<string> texts) : INoticeLessons
    {
        public Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? k, CancellationToken ct) => Task.FromResult<IReadOnlyList<NoticeLesson>>(texts.Select(t => new NoticeLesson(Guid.NewGuid(), t, null, new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero))).ToList());
        public Task<bool> RemoveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<NoticeLesson> SaveAsync(string t, string? k, Guid? m, Guid? c, bool x, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FixedPages(IReadOnlyDictionary<string, string> pages) : IPublicPageReader
    {
        public Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken) =>
            pages.TryGetValue(url.AbsoluteUri, out var text)
                ? Task.FromResult(new PublicPageResult(url, null, text, false))
                : throw new PublicPageException("page_not_found");
    }

    private sealed class TokenMeter : IDisposable
    {
        private readonly MeterListener listener = new();
        public long Input, Output;
        public TokenMeter()
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name is "aegis_llm_input_tokens_total" or "aegis_llm_output_tokens_total") l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            {
                if (instrument.Name == "aegis_llm_input_tokens_total") Interlocked.Add(ref Input, value);
                else if (instrument.Name == "aegis_llm_output_tokens_total") Interlocked.Add(ref Output, value);
            });
            listener.Start();
        }
        public void Dispose() => listener.Dispose();
    }

    private static string CasesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "tests", "eval", "sentinels");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("backend/tests/eval/sentinels not found above the test output");
    }

    private static ServiceProvider Build(string anthropicKey, string? openAiKey, bool taskMode)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:AegisDatabase"] = "Host=unused;Database=unused",
            ["AEGIS_AI_PROVIDER"] = "anthropic", ["ANTHROPIC_API_KEY"] = anthropicKey,
            // same model settings as the dev server compose
            ["AEGIS_ANTHROPIC_CHAT_MODEL"] = "claude-sonnet-5-5", ["AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT"] = "low",
            ["AEGIS_ANTHROPIC_UTILITY_MODEL"] = "claude-haiku-5-5"
        };
        if (!string.IsNullOrWhiteSpace(openAiKey)) settings["OPENAI_API_KEY"] = openAiKey;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<AegisMetrics>();
        if (taskMode) services.ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler(() => new TaskSafeHandler()));
        return services.AddApplication().AddInfrastructure(config).BuildServiceProvider();
    }

    private static T? Get<T>(JsonElement entrada, string name) =>
        entrada.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? JsonSerializer.Deserialize<T>(value.GetRawText(), Json)
            : default;

    private static (string Decision, string? Notice, string? Reason) FromAssessment(SentinelAssessment a) =>
        (a.Outcome == "notify" ? "avisar" : "silencio", a.Summary, a.Reason);

    [Fact]
    public async Task Evaluate()
    {
        var key = Environment.GetEnvironmentVariable("AEGIS_PROBE_ANTHROPIC_KEY");
        var output = Environment.GetEnvironmentVariable("AEGIS_PROBE_OUT");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(output)) return;
        var openAiKey = Environment.GetEnvironmentVariable("AEGIS_PROBE_OPENAI_KEY");
        var only = Environment.GetEnvironmentVariable("AEGIS_PROBE_ONLY")?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var lines = new List<string>();
        File.WriteAllText(output, "");
        try
        {
            await using var main = Build(key, openAiKey, taskMode: false).CreateAsyncScope();
            await using var tasks = Build(key, openAiKey, taskMode: true).CreateAsyncScope();
            var model = main.ServiceProvider.GetRequiredService<IAegisModelClient>();
            var taskModel = tasks.ServiceProvider.GetRequiredService<IAegisModelClient>();
            var metrics = main.ServiceProvider.GetRequiredService<AegisMetrics>();
            var taskMetrics = tasks.ServiceProvider.GetRequiredService<AegisMetrics>();
            var digest = main.ServiceProvider.GetRequiredService<ISentinelDigestWriter>();
            using var meter = new TokenMeter();
            var evaluator = new SentinelEvaluator(model, new FixedContext([]));

            var files = Directory.GetFiles(CasesDirectory(), "*.jsonl").OrderBy(f => f, StringComparer.Ordinal);
            var perSentinel = new Dictionary<string, (int Total, int Passed, int Skipped)>();
            long totalIn = 0, totalOut = 0, totalMs = 0;
            foreach (var file in files)
            foreach (var line in File.ReadLines(file).Where(l => l.Trim().Length > 0))
            {
                var row = JsonDocument.Parse(line).RootElement;
                var id = row.GetProperty("id").GetString()!;
                var sentinel = row.GetProperty("sentinel").GetString()!;
                var esperado = row.GetProperty("esperado").GetString()!;
                if (only is { Length: > 0 } && !only.Contains(sentinel)) continue;
                var e = row.GetProperty("entrada");
                var (in0, out0) = (meter.Input, meter.Output);
                var sw = Stopwatch.StartNew();
                string? decision = null, notice = null, reason = null, error = null, answer = null;
                try
                {
                    switch (sentinel)
                    {
                        case "licoes":
                        case "gmail_geral":
                        {
                            var ctx = Get<List<SentinelContextItem>>(e, "personalContext") ?? [];
                            var ev = new SentinelEvaluator(model, new FixedContext(ctx), new FixedLessons(Get<List<string>>(e, "lessons") ?? []));
                            var r = await ev.AssessGeneralAsync(Get<SentinelObservation>(e, "observation")!, Get<List<SentinelPrior>>(e, "history") ?? [],
                                Now, default, Get<int?>(e, "waitedMinutes"));
                            (decision, notice, reason) = FromAssessment(r);
                            break;
                        }
                        case "gmail_contas_encomendas":
                        {
                            var r = await evaluator.AssessAsync(e.GetProperty("objective").GetString()!, Get<SentinelObservation>(e, "observation")!,
                                Get<List<SentinelPrior>>(e, "history") ?? [], Now, default);
                            (decision, notice, reason) = FromAssessment(r);
                            break;
                        }
                        case "github":
                        {
                            var r = await evaluator.AssessNotificationAsync(e.GetProperty("objective").GetString()!, Get<SentinelObservation>(e, "observation")!,
                                Get<List<SentinelPrior>>(e, "history") ?? [], Now, default);
                            (decision, notice, reason) = FromAssessment(r);
                            break;
                        }
                        case "agenda":
                        {
                            var r = await evaluator.AssessCalendarAsync(Get<SentinelObservation>(e, "observation")!,
                                Get<List<SentinelPrior>>(e, "history") ?? [], Now, default);
                            (decision, notice, reason) = FromAssessment(r);
                            break;
                        }
                        case "noticias":
                        {
                            var selector = new TechnologyNewsSelector(model, NullLogger<TechnologyNewsSelector>.Instance);
                            var r = await selector.SelectAsync(e.GetProperty("interests").GetString()!,
                                Get<List<TechnologyNewsArticle>>(e, "articles")!, Get<List<SentinelKnownFact>>(e, "previous") ?? [],
                                DateTimeOffset.Parse(e.GetProperty("now").GetString()!, CultureInfo.InvariantCulture),
                                e.GetProperty("maximum").GetInt32(), default);
                            decision = r.Stories.Count > 0 ? "avisar" : "silencio";
                            notice = string.Join(" | ", r.Stories.Select(s => s.Title + ": " + s.Summary));
                            reason = r.SilentReason;
                            break;
                        }
                        case "tarefas":
                        {
                            var pages = new FixedPages(Get<Dictionary<string, string>>(e, "pages") ?? []);
                            var researcher = new SentinelTaskResearcher(taskModel, pages,
                                new WebSearchOptions { Enabled = true, MaxSearchActionsPerTurn = 0 }, taskMetrics,
                                NullLogger<AegisToolLoop>.Instance, TimeProvider.System);
                            var r = await researcher.ResearchAsync(e.GetProperty("objective").GetString()!,
                                Get<List<SentinelKnownFact>>(e, "recent") ?? [], e.GetProperty("maximum").GetInt32(), default);
                            decision = r.Facts.Count > 0 || r.LoginHelp is not null ? "avisar" : "silencio";
                            notice = string.Join(" | ", r.Facts.Select(f => f.Text));
                            reason = $"rejected={r.RejectedFacts}";
                            break;
                        }
                        case "chat":
                        {
                            var q = e.GetProperty("pergunta").GetString()!;
                            var markers = Get<List<string>>(e, "marcadores") ?? [];
                            var comments = Get<List<string>>(e, "marcadoresDeComentario") ?? [];
                            var built = await new PromptBuilder(new RuntimeContextProvider()).BuildPromptAsync([], q);
                            var loop = new AegisToolLoop(model, new AegisToolRegistry([new PublicPageReadTool(
                                    main.ServiceProvider.GetRequiredService<IPublicPageReader>())]),
                                NullLogger<AegisToolLoop>.Instance, metrics, new WebSearchOptions { Enabled = true, MaxSearchActionsPerTurn = 20 });
                            var text = new StringBuilder();
                            var ctx = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), q);
                            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                            await foreach (var chunk in loop.StreamAsync(new ModelRequest(built.Prompt, q, InputItems: built.InputItems,
                                ReplyStyleInstructions: built.ReplyStyleInstructions), ctx, cts.Token))
                                if (!chunk.IsDone && chunk.Content is { } c) text.Append(c);
                            answer = text.ToString();
                            var ressalva = markers.Any(m => answer.Contains(m, StringComparison.OrdinalIgnoreCase));
                            var comentario = comments.Any(m => answer.Contains(m, StringComparison.OrdinalIgnoreCase));
                            decision = esperado == "avisar" ? (ressalva ? "avisar" : "silencio") : (comentario ? "avisar" : "silencio");
                            reason = $"ressalva={ressalva} comentario={comentario}";
                            break;
                        }
                        case "juncao":
                        {
                            var summaries = Get<List<string>>(e, "resumos") ?? [];
                            var lines2 = await digest.WriteAsync(summaries, default);
                            decision = lines2 is not null && lines2.Any(l => l.Items.Count >= 2) ? "avisar" : "silencio";
                            notice = lines2 is null ? "(nulo: sem junção)" : string.Join(" | ", lines2.Select(l => l.Text));
                            break;
                        }
                        default: error = "unknown sentinel " + sentinel; break;
                    }
                }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
                sw.Stop();
                var tokIn = meter.Input - in0;
                var tokOut = meter.Output - out0;
                var skipped = decision == "pulado";
                var passed = !skipped && error is null && decision == esperado;
                var stats = perSentinel.GetValueOrDefault(sentinel);
                perSentinel[sentinel] = (stats.Total + 1, stats.Passed + (passed ? 1 : 0), stats.Skipped + (skipped ? 1 : 0));
                totalIn += tokIn; totalOut += tokOut; totalMs += sw.ElapsedMilliseconds;
                lines.Add(JsonSerializer.Serialize(new
                {
                    id, sentinel, esperado, decisao = decision ?? "erro", passou = skipped ? (bool?)null : passed,
                    motivo_modelo = reason, aviso = notice, resposta = answer, tokens_entrada = tokIn, tokens_saida = tokOut,
                    latencia_ms = sw.ElapsedMilliseconds, erro = error
                }, Json));
                File.AppendAllLines(output, [lines[^1]]); // partial results survive a crash or kill
            }
            // taxa is passed / (total - skipped); null when every case of the sentinel was skipped.
            var summary = perSentinel.ToDictionary(kv => kv.Key, kv =>
            {
                var run = kv.Value.Total - kv.Value.Skipped;
                return new { casos = kv.Value.Total, passaram = kv.Value.Passed, pulados = kv.Value.Skipped,
                    taxa = run > 0 ? Math.Round((double)kv.Value.Passed / run, 3) : (double?)null };
            });
            lines.Add(JsonSerializer.Serialize(new
            {
                resumo = summary, total_casos = perSentinel.Values.Sum(v => v.Total),
                total_passaram = perSentinel.Values.Sum(v => v.Passed), tokens_entrada = totalIn, tokens_saida = totalOut,
                latencia_total_ms = totalMs, anthropic_web_ferramentas_removidas_em_tarefas = Volatile.Read(ref stripped)
            }, Json));
        }
        catch (Exception ex) { lines.Add("PROBE CRASHED: " + ex.GetType().Name + " " + ex.Message); }
        File.AppendAllLines(output, lines.Where(l => l.StartsWith("{\"resumo\"") || l.StartsWith("PROBE")));
    }
}
