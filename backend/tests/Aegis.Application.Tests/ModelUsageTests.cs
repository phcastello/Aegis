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
        // 1M fresh + 1M read + 1M 5-minute write + 1M 1-hour write + 1M output + 1000 searches on Sonnet 5.6.
        Assert.Equal(2m + 0.10m + 2.5m + 4m + 10m + 10m, ModelPricing.Cost("claude-sonnet-5-6-20270101", 1_000_000, 1_000_000, 1_000_000, 1_000_000, 1_000_000, 1000));
        Assert.Equal(ModelPricing.Find("claude-sonnet-5-6"), ModelPricing.Find("claude-sonnet-5-5"));
        Assert.Equal(0.5m, ModelPricing.Cost("claude-haiku-5-5", 0, 0, 0, 0, 1_000_000, 0));
        Assert.Null(ModelPricing.Cost("gpt-unknown", 1, 1, 1, 1, 1, 1));
        Assert.Null(ModelPricing.Cost(null, 1, 1, 1, 1, 1, 1));
    }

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
                    cache_creation = new { ephemeral_5m_input_tokens = 20, ephemeral_1h_input_tokens = 50 },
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
        Assert.Equal(new ModelUsageRow("sentinel_evaluation", "anthropic", "claude-haiku-5-5", 5, 100, 20, 50, 9, 2), row);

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
        Assert.Equal(new ModelUsageRow("title", "anthropic", "claude-haiku-5-5", 10, 7, 2, 0, 5), Assert.Single(ledger.Rows));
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
