// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ModelUsageTests
{
    private sealed class Ledger : IModelUsageLedger
    {
        public List<ModelUsageRow> Rows { get; } = [];
        public void Record(ModelUsageRow row) => Rows.Add(row);
    }

    [Theory]
    [InlineData(null, false, "chat")]
    [InlineData(null, true, "voice")]
    [InlineData("Chat", false, "chat")]
    [InlineData("sentinel_evaluation", false, "sentinel_evaluation")]
    public void PurposeComesFromTheCallerTheTagOrTheChannel(string? tag, bool voice, string expected) =>
        Assert.Equal(expected, new ModelRequest("", "", Voice: voice,
            Metadata: tag is null ? null : new Dictionary<string, string> { ["purpose"] = tag }).UsePurpose);

    [Fact]
    public void AnExplicitUseWinsOverTheTag() =>
        Assert.Equal("research", new ModelRequest("", "", Voice: true,
            Metadata: new Dictionary<string, string> { ["purpose"] = "other" }) { Use = "research" }.UsePurpose);

    [Fact]
    public void PricesFollowTheModelPrefixAndAnUnknownModelHasNone()
    {
        // 1M fresh + 1M read + 1M write + 1M output + 1000 searches on Sonnet 5.6.
        Assert.Equal(2m + 0.10m + 2.5m + 10m + 10m, ModelPricing.Cost("claude-sonnet-5-6-20270101", 1_000_000, 1_000_000, 1_000_000, 1_000_000, 1000));
        Assert.Equal(ModelPricing.Find("claude-sonnet-5-6"), ModelPricing.Find("claude-sonnet-5-5"));
        Assert.Equal(0.5m, ModelPricing.Cost("claude-haiku-5-5", 0, 0, 0, 1_000_000, 0));
        Assert.Null(ModelPricing.Cost("gpt-unknown", 1, 1, 1, 1, 1));
        Assert.Null(ModelPricing.Cost(null, 1, 1, 1, 1, 1));
    }

    [Theory]
    [InlineData("claude-sonnet-5-7")]
    [InlineData("claude-sonnet-5-60")]
    [InlineData("claude-opus-5-7")]
    [InlineData("claude-opus-5")]
    [InlineData("claude-haiku-5-6")]
    [InlineData("claude-sonnet-5")]
    public void AModelNotOnTheListNeverGetsTheGuessedPriceOfItsFamily(string model) => Assert.Null(ModelPricing.Find(model));

    [Fact]
    public async Task EveryClaudeRoundLeavesARowWithTheCacheSplitAndAFailureLeavesAnEmptyOne()
    {
        var fail = false;
        var handler = new Handler(() => fail
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                id = "m", role = "assistant", stop_reason = "end_turn", content = new[] { new { type = "text", text = "oi" } },
                usage = new
                {
                    input_tokens = 5, cache_read_input_tokens = 100, cache_creation_input_tokens = 70, output_tokens = 9,
                    server_tool_use = new { web_search_requests = 2 }
                }
            }) });
        using var http = handler.Client();
        using var metrics = new AegisMetrics();
        var ledger = new Ledger();
        var client = new AnthropicMessagesClient(http, Options.Create(new AnthropicOptions { ApiKey = "test-key" }), metrics, ledger: ledger);
        var request = new ModelToolRequest(new ModelRequest("", "", Metadata: new Dictionary<string, string> { ["purpose"] = "sentinel_evaluation" },
            InputItems: [JsonSerializer.SerializeToElement(new { role = "user", content = "x" })], Model: "claude-haiku-5-5", ReasoningEffort: "low"), []);

        await client.RespondWithToolsAsync(request);
        var row = Assert.Single(ledger.Rows);
        Assert.Equal(new ModelUsageRow("sentinel_evaluation", "anthropic", "claude-haiku-5-5", 5, 100, 70, 9, 2), row);

        fail = true;
        await Assert.ThrowsAnyAsync<Exception>(() => client.RespondWithToolsAsync(request));
        Assert.Equal(new ModelUsageRow("sentinel_evaluation", "anthropic", "claude-haiku-5-5", Succeeded: false), ledger.Rows[1]);
    }

    [Fact]
    public async Task HelperCallsLeaveARowNamedAfterTheirJob()
    {
        var handler = new Handler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
        {
            model = "claude-haiku-5-5", stop_reason = "end_turn", content = new[] { new { type = "text", text = "Titulo" } },
            usage = new { input_tokens = 10, cache_read_input_tokens = 7, cache_creation_input_tokens = 2, output_tokens = 5 }
        }) });
        using var http = handler.Client();
        var ledger = new Ledger();
        var auxiliary = new AuxiliaryModelClient(http, Options.Create(new AiProviderOptions { DefaultProvider = "anthropic" }),
            Options.Create(new AnthropicOptions { ApiKey = "k" }), ledger: ledger);
        await auxiliary.SendAsync(http, null, new AuxiliaryPrompt("p", "i", 16, "m", "low", Purpose: "title"), default);
        // The ledger keeps the provider's own split: the 10 fresh tokens are not 19.
        Assert.Equal(new ModelUsageRow("title", "anthropic", "claude-haiku-5-5", 10, 7, 2, 5), Assert.Single(ledger.Rows));
    }

    [NodePostgresTests.PostgresFact]
    public async Task RowsAreStoredSummedAndPrunedAndAnUnreachableDatabaseNeverThrows()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("AEGIS_NODE_TEST_DATABASE"));
        if (connection.Database != "aegis_nodes_test") throw new InvalidOperationException("Only disposable aegis_nodes_test is accepted.");
        var schema = "model_usage_" + Guid.NewGuid().ToString("N");
        connection.SearchPath = schema;
        AegisDbContext Create() => new(new DbContextOptionsBuilder<AegisDbContext>().UseNpgsql(connection.ConnectionString,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);
        await using var setup = Create();
        await setup.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        try
        {
            await setup.Database.MigrateAsync();
            var services = new ServiceCollection().AddScoped(_ => Create()).BuildServiceProvider();
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero));
            var ledger = new ModelUsageLedger(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ModelUsageLedger>.Instance, clock);
            Assert.True(await ledger.WriteAsync(new("chat", "anthropic", "claude-sonnet-5-6", 1_000_000)));
            Assert.True(await ledger.WriteAsync(new("chat", "anthropic", "mystery", 5, Succeeded: false)));
            var report = await ModelUsageReport.ReadAsync(Create(), clock.Now, clock.Now.AddHours(-3));
            Assert.Equal(["today", "days7", "days30"], report.Periods.Select(period => period.Key));
            var line = Assert.Single(report.Periods[0].Lines);
            Assert.Equal(new ModelUsageLine("chat", 2, 1_000_005, 0, 0, 0, 2m, 1, 1), line);

            // The screen's own entry point: local midnight carries the -03:00 offset, which Npgsql refuses as a timestamptz parameter.
            var viaController = await new Aegis.Api.Controllers.ModelUsageController(Create(), clock).Get(default);
            Assert.Equal(2, Assert.Single(viaController.Periods[0].Lines).Calls);
            var offsetStart = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(-3));
            Assert.Equal(2, Assert.Single((await ModelUsageReport.ReadAsync(Create(), clock.Now, offsetStart)).Periods[0].Lines).Calls);

            // Past 13 months both rows go, the first write of the next day prunes, and the new row stays.
            clock.Now = clock.Now.AddDays(400);
            Assert.True(await ledger.WriteAsync(new("title", "anthropic", "claude-haiku-5-5", 1)));
            await using var db = Create();
            Assert.Equal(["title"], await db.ModelUsage.Select(item => item.Purpose).ToListAsync());

            var broken = new ModelUsageLedger(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
                NullLogger<ModelUsageLedger>.Instance);
            Assert.False(await broken.WriteAsync(new("chat", "anthropic", "m")));
        }
        finally { await setup.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }

    private static string Start(string model) => "data: " + JsonSerializer.Serialize(new
    {
        type = "message_start",
        message = new
        {
            id = "m", type = "message", role = "assistant", model, content = Array.Empty<object>(),
            usage = new { input_tokens = 5, cache_read_input_tokens = 100, cache_creation_input_tokens = 70, output_tokens = 1 }
        }
    }) + "\n\n";

    // A response that sends its first frames and then stops, is cancelled, or times out while the owner waits.
    private sealed class HalfStream(string first, Func<Task> then) : Stream
    {
        private byte[]? data = Encoding.UTF8.GetBytes(first);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (data is { } bytes) { data = null; bytes.CopyTo(buffer); return bytes.Length; }
            await then();
            ct.ThrowIfCancellationRequested();
            return 0;
        }
    }

    // stop: the owner presses stop; timeout: the HTTP client gives up; error: the provider sends an error frame.
    private static Exception Failure(string how, CancellationTokenSource owner)
    {
        if (how == "stop") owner.Cancel();
        return how switch
        {
            "stop" => new OperationCanceledException(owner.Token),
            "timeout" => new TaskCanceledException("timed out", new TimeoutException()),
            _ => new HttpRequestException("connection reset")
        };
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("timeout")]
    [InlineData("error")]
    public async Task ACallCutShortOnTheStreamStillWritesTheUsageTheProviderAlreadyCounted(string how)
    {
        using var owner = new CancellationTokenSource();
        var body = Start("claude-haiku-5-5") + (how == "error" ? "data: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\"}}\n\n" : "");
        var handler = new Handler2((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new HalfStream(body, () => how == "error" ? Task.CompletedTask : throw Failure(how, owner)))
        }));
        using var http = handler.Client();
        using var metrics = new AegisMetrics();
        var ledger = new Ledger();
        var client = new AnthropicMessagesClient(http, Options.Create(new AnthropicOptions { ApiKey = "k" }), metrics, ledger: ledger);
        var request = new ModelToolRequest(new ModelRequest("", "", InputItems: [JsonSerializer.SerializeToElement(new { role = "user", content = "x" })],
            Model: "claude-haiku-5-5", ReasoningEffort: "low"), []);

        await Assert.ThrowsAnyAsync<Exception>(async () => { await foreach (var _ in client.RespondWithToolsStreamAsync(request, owner.Token)) { } });
        Assert.Equal(new ModelUsageRow("chat", "anthropic", "claude-haiku-5-5", 5, 100, 70, 1, Succeeded: false), Assert.Single(ledger.Rows));
    }

    [Theory]
    [InlineData("stop", true)]
    [InlineData("timeout", true)]
    [InlineData("error", true)]
    [InlineData("stop", false)]
    [InlineData("timeout", false)]
    [InlineData("error", false)]
    public async Task ACallCutShortBeforeAnyCountLeavesOneEmptyFailedRowOnEveryClient(string how, bool streamed)
    {
        var owner = new CancellationTokenSource();
        var handler = new Handler2((_, _) => throw Failure(how, owner));
        using var http = handler.Client();
        using var metrics = new AegisMetrics();
        var ledger = new Ledger();
        var anthropic = new AnthropicMessagesClient(http, Options.Create(new AnthropicOptions { ApiKey = "k" }), metrics, ledger: ledger);
        var openAi = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "k" }), metrics,
            NullLogger<OpenAIResponsesClient>.Instance, ledger: ledger);
        var request = new ModelToolRequest(new ModelRequest("", "", InputItems: [JsonSerializer.SerializeToElement(new { role = "user", content = "x" })],
            Model: "claude-haiku-5-5", ReasoningEffort: "low"), []);
        async Task Run(IAegisModelClient client)
        {
            if (streamed) await foreach (var _ in client.RespondWithToolsStreamAsync(request, owner.Token)) { }
            else await client.RespondWithToolsAsync(request, owner.Token);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => Run(anthropic));
        owner = new();
        await Assert.ThrowsAnyAsync<Exception>(() => Run(openAi));
        owner = new();
        var auxiliary = new AuxiliaryModelClient(http, Options.Create(new AiProviderOptions { DefaultProvider = "anthropic" }),
            Options.Create(new AnthropicOptions { ApiKey = "k" }), ledger: ledger);
        await Assert.ThrowsAnyAsync<Exception>(() => auxiliary.SendAsync(http, null, new AuxiliaryPrompt("p", "i", 16, "m", "low", Purpose: "title"), owner.Token));

        Assert.Equal(["chat:anthropic", "chat:openai", "title:anthropic"], ledger.Rows.Select(row => row.Purpose + ":" + row.Provider));
        Assert.All(ledger.Rows, row => Assert.Equal(new ModelUsageRow(row.Purpose, row.Provider, row.Model, Succeeded: false), row));
    }

    [Fact]
    public async Task TheRefusalReplyIsOneRoundWithoutTheEndOfRequestEntryAndCountsAsRefusal()
    {
        var bodies = new List<string>();
        var handler = new Handler2(async (message, ct) =>
        {
            bodies.Add(await message.Content!.ReadAsStringAsync(ct));
            var refused = bodies.Count == 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                id = "m", role = "assistant", model = "claude-opus-5-6", stop_reason = refused ? "refusal" : "end_turn",
                content = refused ? Array.Empty<object>() : [new { type = "text", text = "Nao posso ajudar com isso." }],
                usage = new { input_tokens = 3, output_tokens = 2 }
            }) };
        });
        using var http = handler.Client();
        using var metrics = new AegisMetrics();
        var ledger = new Ledger();
        var client = new AnthropicMessagesClient(http, Options.Create(new AnthropicOptions { ApiKey = "k" }), metrics, ledger: ledger);
        var request = new ModelToolRequest(new ModelRequest("", "pedido", InputItems: [JsonSerializer.SerializeToElement(new { role = "user", content = "x" })],
            Model: "claude-opus-5-6") { AnswerRefusals = true }, []);

        var answer = await client.RespondWithToolsAsync(request);
        Assert.Contains("Nao posso ajudar", answer.Content);
        Assert.Equal(["chat", "refusal"], ledger.Rows.Select(row => row.Purpose));
        Assert.True(JsonDocument.Parse(bodies[0]).RootElement.TryGetProperty("cache_control", out _));
        Assert.False(JsonDocument.Parse(bodies[1]).RootElement.TryGetProperty("cache_control", out _));
    }

    private sealed class Handler2(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public HttpClient Client() => new(this) { BaseAddress = new Uri("https://api.anthropic.com/") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => reply(request, ct);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        public HttpClient Client() => new(this) { BaseAddress = new Uri("https://api.anthropic.com/") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(reply());
    }
}
