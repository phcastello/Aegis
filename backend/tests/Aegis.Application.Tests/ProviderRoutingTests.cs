// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Runtime.CompilerServices;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Infrastructure;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ProviderRoutingTests
{
    private static readonly ModelToolRequest Request = new(new("policy", "test"), []);

    private static ServiceProvider Services(string? primary, string? fallback, string? openAi, string? anthropic)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AegisDatabase"] = "Host=unused;Database=unused",
            ["AEGIS_AI_PROVIDER"] = primary, ["AEGIS_AI_FALLBACK_PROVIDER"] = fallback,
            ["OPENAI_API_KEY"] = openAi, ["ANTHROPIC_API_KEY"] = anthropic
        }).Build();
        return new ServiceCollection().AddLogging().AddSingleton<AegisMetrics>()
            .AddInfrastructure(config).BuildServiceProvider();
    }

    [Theory]
    [InlineData("true", 20000, 110)]
    [InlineData("false", 2000, 30)]
    public void ClaimExtractionHasRoomForItsLimitWithTheInstalledSettings(string claims, int tokens, int seconds)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AegisDatabase"] = "Host=unused;Database=unused",
            ["OPENAI_API_KEY"] = "test", ["AEGIS_MEMORY_CLAIMS_ENABLED"] = claims,
            ["AEGIS_MEMORY_EXTRACTION_TIMEOUT_SECONDS"] = "30", ["AEGIS_MEMORY_EXTRACTION_MAX_OUTPUT_TOKENS"] = "2000"
        }).Build();
        using var services = new ServiceCollection().AddLogging().AddSingleton<AegisMetrics>()
            .AddInfrastructure(config).BuildServiceProvider();
        var options = services.GetRequiredService<Aegis.Application.Memory.MemoryAutomaticOptions>();
        Assert.Equal((tokens, seconds), (options.MaxOutputTokens, options.TimeoutSeconds));
    }

    [Theory]
    [InlineData(null, null, "openai", null)]
    [InlineData("OpenAI", " ", "openai", null)]
    [InlineData("anthropic", "null", "anthropic", null)]
    [InlineData(" Anthropic ", "OpenAI", "anthropic", "openai")]
    [InlineData("openai", "anthropic", "openai", "anthropic")]
    public void EnvironmentOnlyRequiresSelectedKeys(string? primary, string? fallback, string expected, string? backup)
    {
        using var services = Services(primary, fallback, expected == "openai" || backup == "openai" ? "fake" : null,
            expected == "anthropic" || backup == "anthropic" ? "fake" : null);
        services.GetRequiredService<IStartupValidator>().Validate();
        var route = services.GetRequiredService<IOptions<AiProviderOptions>>().Value;
        Assert.Equal(expected, route.DefaultProvider);
        Assert.Equal(backup, route.FallbackProvider);
        Assert.IsType<RoutedModelClient>(services.GetRequiredService<IAegisModelClient>());
        Assert.IsType(expected == "openai" ? typeof(OpenAIResponsesClient) : typeof(AnthropicMessagesClient),
            services.GetRequiredKeyedService<IAegisModelClient>(expected));
    }

    [Theory]
    [InlineData("kimi", "", "fake", "fake")]
    [InlineData("openai", "unknown", "fake", "fake")]
    [InlineData("anthropic", "ANTHROPIC", null, "fake")]
    [InlineData("anthropic", null, "fake", "")]
    [InlineData("openai", "anthropic", "fake", null)]
    [InlineData("anthropic", "openai", null, "fake")]
    public void RejectsUnusableRoutesAtStartup(string primary, string? fallback, string? openAi, string? anthropic)
    {
        using var services = Services(primary, fallback, openAi, anthropic);
        Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IStartupValidator>().Validate());
    }

    [Theory]
    [InlineData(null, "openai", 2)]
    [InlineData(408, "openai", 2)]
    [InlineData(429, "openai", 2)]
    [InlineData(503, "openai", 2)]
    [InlineData(401, "openai", 1)]
    [InlineData(403, "openai", 1)]
    [InlineData(400, "openai", 1)]
    [InlineData(503, null, 1)]
    public async Task FailoverIsOptInAndBoundedEvenIfBothServicesFail(int? status, string? fallback, int attempts)
    {
        var calls = new List<string>();
        var router = Route(name => new Stub(_ =>
        {
            calls.Add(name);
            throw new LlmRequestException("Unavailable", new(name, "mock", false, 1, "{}", status, null, null, null),
                status.HasValue ? null : new HttpRequestException());
        }), fallback);
        var failure = await Assert.ThrowsAsync<LlmRequestException>(() => router.RespondWithToolsAsync(Request));
        Assert.Equal(attempts, calls.Count);
        Assert.Equal(attempts == 2 ? "openai" : "anthropic", failure.AuditData.Provider);
    }

    [Theory]
    [InlineData(400, "invalid_request_error", "Your credit balance is too low to access the Anthropic API. Please go to Plans & Billing to upgrade or purchase credits.", 2)]
    [InlineData(400, "invalid_request_error", "You have reached your specified API usage limits.", 2)]
    [InlineData(402, "billing_error", "Payment required.", 2)]
    [InlineData(400, "invalid_request_error", "messages: at least one message is required", 1)]
    [InlineData(400, "invalid_request_error", null, 1)]
    public async Task AnAccountWithoutCreditSwitchesButARefusedRequestDoesNot(int status, string type, string? message, int attempts)
    {
        foreach (var stream in new[] { false, true })
        {
            var calls = new List<string>();
            var router = Route(name => new Stub(_ =>
            {
                calls.Add(name);
                throw new LlmRequestException("Refused", new(name, "mock", stream, 1, "{}", status, null, null, null),
                    new ProviderHttpException(status, System.Text.Json.JsonSerializer.Serialize(new { type = "error", error = new { type, message } })));
            }), "openai");
            await Assert.ThrowsAsync<LlmRequestException>(async () =>
            {
                if (!stream) { await router.RespondWithToolsAsync(Request); return; }
                await foreach (var _ in router.RespondWithToolsStreamAsync(Request)) { }
            });
            Assert.Equal(attempts, calls.Count);
        }
    }

    [Fact]
    public async Task DoesNotSwitchAfterCancellationOrFirstVisibleChunk()
    {
        using var cts = new CancellationTokenSource();
        var router = Route(name =>
        {
            Assert.Equal("anthropic", name);
            return new Stub(_ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => router.RespondWithToolsAsync(Request, cts.Token));

        var calls = new List<string>();
        router = Route(name =>
        {
            calls.Add(name);
            return new Stub(_ => throw new HttpRequestException(), partial: true);
        });
        await using var stream = router.RespondWithToolsStreamAsync(Request).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("started", stream.Current.Content);
        await Assert.ThrowsAsync<HttpRequestException>(() => stream.MoveNextAsync().AsTask());
        Assert.Equal(["anthropic"], calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ToolTurnPinsProviderAndNextTurnStartsFresh(bool stream, bool firstCallFails)
    {
        var calls = new List<string>();
        var tool = new CountingTool();
        var router = Route(provider => new Stub(request =>
        {
            calls.Add(provider);
            if (firstCallFails && calls.Count == 1) throw new HttpRequestException();
            if (request.ContinuationProvider is not null)
            {
                Assert.Contains(request.InputItems!, item => item.TryGetProperty("type", out var type)
                    && type.GetString() == "function_call_output");
                if (!firstCallFails) throw new HttpRequestException();
            }
            ModelToolCall[] actions = tool.Count == 0 ? [new("id", tool.Name, JsonSerializer.SerializeToElement(new { }))] : [];
            return new("ok", provider, "mock", ModelPurpose.Chat, actions, [], null, null,
                new(provider, "mock", true, 1, "{}", 200, "{}", null, null));
        }));
        using var metrics = new AegisMetrics();
        var loop = new AegisToolLoop(router, new AegisToolRegistry([tool]), NullLogger<AegisToolLoop>.Instance, metrics);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "test");
        async Task Run()
        {
            if (stream)
            {
                await foreach (var _ in loop.StreamAsync(Request.Request, context)) { }
            }
            else await loop.RunAsync(Request.Request, context);
        }

        if (firstCallFails) await Run();
        else await Assert.ThrowsAsync<HttpRequestException>(Run);
        Assert.Equal(1, tool.Count);
        Assert.Equal(firstCallFails ? new[] { "anthropic", "openai", "openai" } : ["anthropic", "anthropic"], calls);
        Assert.Equal("anthropic", (await router.RespondWithToolsAsync(Request)).Provider);
    }

    private static RoutedModelClient Route(Func<string, IAegisModelClient> resolve, string? fallback = "openai") =>
        new(Options.Create(new AiProviderOptions { DefaultProvider = "anthropic", FallbackProvider = fallback }),
            resolve, NullLogger<RoutedModelClient>.Instance);

    private sealed class Stub(Func<ModelToolRequest, ModelToolResponse> respond, bool partial = false) : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(respond(request));

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (partial) yield return new("started", false, [], []);
            var final = await RespondWithToolsAsync(request, cancellationToken);
            yield return new(null, true, final.ToolCalls, final.OutputItems, Provider: final.Provider, Model: final.Model,
                Purpose: final.Purpose, AuditData: final.AuditData);
        }
    }

    private sealed class CountingTool : IAegisTool
    {
        public int Count { get; private set; }
        public string Name => "reminder_create";
        public string Description => "Test action";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.FromResult(new AegisToolResult(true, "{}"));
        }
    }
}
