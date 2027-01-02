// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Sentinels;
using Aegis.Infrastructure.Titles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AuxiliaryModelClientTests
{
    private const string Summary = "Novo prazo em 12 de janeiro.";
    private static readonly MemoryExtractionInput Input = new("Prefiro backend.", [], [], [], []);

    [Fact]
    public async Task AnthropicRoutesAllThreeJobsWithoutOpenAiKeyAndPreservesSchemasAndValidation()
    {
        var requests = new List<JsonElement>();
        var openAi = new Handler((_, _) => throw new InvalidOperationException());
        var anthropic = new Handler((request, body) =>
        {
            Assert.Equal("/v1/messages", request.RequestUri!.AbsolutePath);
            Assert.Equal("claude-key", Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.Null(request.Headers.Authorization);
            var reply = requests.Count switch
            {
                0 => "Novo prazo",
                1 => """{"candidates":[]}""",
                2 => """{"title":"Novo prazo","body":"Novo prazo em 12 de janeiro."}""",
                _ => """{"title":"Novo prazo","body":"Novo prazo em 13 de janeiro."}"""
            };
            requests.Add(body);
            return Message(reply);
        });
        using var claude = anthropic.Client();
        using var open = openAi.Client();
        using var metrics = new AegisMetrics();
        var routing = Router(claude, "anthropic");
        var title = new OpenAiTitleGenerator(open, Options.Create(new TitleOptions()), Options.Create(new OpenAIOptions()),
            NullLogger<OpenAiTitleGenerator>.Instance, routing);
        var extraction = new OpenAiMemoryExtractionClient(open, new MemoryAutomaticOptions(), metrics, auxiliary: routing);
        var preview = new SentinelNotificationPreviewGenerator(open, Options.Create(new OpenAIOptions()), routing);

        Assert.Equal("Novo prazo", await title.GenerateAsync("Qual o prazo?", Summary));
        Assert.Empty((await extraction.ExtractAsync(Input, default)).Candidates);
        Assert.Equal(Summary, (await preview.GenerateAsync(Summary, default))?.Body);
        Assert.Null(await preview.GenerateAsync(Summary, default));
        Assert.Equal(0, openAi.Count);
        Assert.Equal(4, requests.Count);
        Assert.All(requests, body =>
        {
            Assert.Equal("claude-haiku-5-5", body.GetProperty("model").GetString());
            Assert.Equal("disabled", body.GetProperty("thinking").GetProperty("type").GetString());
            Assert.False(body.TryGetProperty("tools", out _));
            Assert.False(body.TryGetProperty("store", out _));
            Assert.Equal("user", Assert.Single(body.GetProperty("messages").EnumerateArray()).GetProperty("role").GetString());
        });
        Assert.False(requests[0].GetProperty("output_config").TryGetProperty("format", out _));
        var policy = Assert.Single(requests[1].GetProperty("system").EnumerateArray());
        Assert.Equal(OpenAiMemoryExtractionClient.Policy, policy.GetProperty("text").GetString());
        Assert.Equal("ephemeral", policy.GetProperty("cache_control").GetProperty("type").GetString());
        Assert.Contains(Input.Target, UserInput(requests[1]));
        Assert.Equal(Summary, UserInput(requests[2]));
        Assert.True(Schema(requests[1]).GetProperty("properties").TryGetProperty("candidates", out _));
        Assert.False(Schema(requests[2]).GetProperty("additionalProperties").GetBoolean());
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(503)]
    [InlineData(0)]
    public async Task TransientOpenAiFailureUsesMessagesOnceWithIndependentAuthenticationAndUsage(int status)
    {
        var first = new Handler((request, body) =>
        {
            Assert.Equal("Bearer legacy-key", request.Headers.Authorization?.ToString());
            Assert.False(request.Headers.Contains("x-api-key"));
            return status == 0 ? throw new HttpRequestException() : new((HttpStatusCode)status);
        });
        var second = new Handler((request, body) =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("claude-key", Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.Equal("my-model", body.GetProperty("model").GetString());
            return Message("done");
        });
        using var open = first.Client();
        using var claude = second.Client();
        var routing = Router(claude, "openai", "anthropic", "my-model");
        var result = await routing.SendAsync(open, "legacy-key", new("policy", "input", 64, "model", "low"), default);
        Assert.Equal("done", result.Text);
        Assert.Equal(19, result.InputTokens);
        Assert.Equal(5, result.OutputTokens);
        Assert.Equal(7, result.CachedTokens);
        Assert.Equal(2, result.CacheWriteTokens);
        Assert.Equal(1, first.Count);
        Assert.Equal(1, second.Count);
    }

    [Theory]
    [InlineData(503, "")]
    [InlineData(400, """{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low to access the Anthropic API."}}""")]
    public async Task AnthropicFallbackUsesSeparateExtractionKeyAndOriginalSchema(int status, string refusal)
    {
        var second = new Handler((request, body) =>
        {
            Assert.Equal("Bearer memory-key", request.Headers.Authorization?.ToString());
            Assert.False(request.Headers.Contains("x-api-key"));
            Assert.Equal("/v1/responses", request.RequestUri!.AbsolutePath);
            var format = body.GetProperty("text").GetProperty("format");
            Assert.Equal("aegis_memory_extraction", format.GetProperty("name").GetString());
            Assert.True(format.GetProperty("strict").GetBoolean());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { output_text = """{"candidates":[]}""" }) };
        });
        var first = new Handler((_, _) => new((HttpStatusCode)status) { Content = new StringContent(refusal) });
        using var open = second.Client();
        using var claude = first.Client();
        using var metrics = new AegisMetrics();
        var memory = new OpenAiMemoryExtractionClient(open, new MemoryAutomaticOptions { ApiKey = "memory-key" },
            metrics, auxiliary: Router(claude, "anthropic", "openai"));
        Assert.Empty((await memory.ExtractAsync(Input, default)).Candidates);
        Assert.Equal(1, first.Count);
        Assert.Equal(1, second.Count);
    }

    [Theory]
    [InlineData(401, "openai", "memory_extraction_auth_failed")]
    [InlineData(400, "openai", "memory_extraction_rejected")]
    [InlineData(503, null, "memory_extraction_unavailable")]
    [InlineData(200, "openai", "memory_extraction_invalid_response")]
    public async Task FailedOrIncompleteAnswerDoesNotSendPrivateDataToAnotherProvider(int status, string? fallback, string code)
    {
        var first = new Handler((_, _) => status == 200
            ? Message("""{"candidates":[]}""", "max_tokens") : new((HttpStatusCode)status));
        var second = new Handler((_, _) => throw new HttpRequestException());
        using var open = second.Client();
        using var claude = first.Client();
        using var metrics = new AegisMetrics();
        var memory = new OpenAiMemoryExtractionClient(open, new MemoryAutomaticOptions { ApiKey = "memory-key" },
            metrics, auxiliary: Router(claude, "anthropic", fallback));
        var error = await Assert.ThrowsAsync<MemoryExtractionException>(() => memory.ExtractAsync(Input, default));
        Assert.Equal(code, error.Code);
        Assert.Equal(1, first.Count);
        Assert.Equal(0, second.Count);
    }

    [Fact]
    public async Task AnthropicSchemaDropsWhatMessagesRejectsAtEveryDepthAndOpenAiKeepsTheOriginal()
    {
        var schema = JsonSerializer.Deserialize<JsonElement>("""
            {"type":"object","properties":{"maxItems":{"type":"integer"},"claims":{"type":"array","maxItems":8,
            "items":{"type":"object","properties":{"tags":{"type":"array","maxItems":3,"items":{"type":"string"}},
            "size":{"type":["string","null"],"enum":["small","large",null]},"color":{"type":"string","enum":["red"]},
            "note":{"type":["string","null"]}}}}}}
            """);
        var anthropicBodies = new List<JsonElement>();
        var openAiBodies = new List<JsonElement>();
        var anthropic = new Handler((_, body) => { anthropicBodies.Add(body); return Message("ok"); });
        var openAi = new Handler((_, body) =>
        {
            openAiBodies.Add(body);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { output_text = "ok" }) };
        });
        using var claude = anthropic.Client();
        using var open = openAi.Client();
        var prompt = new AuxiliaryPrompt("policy", "input", 64, "model", "low", "aegis_test", schema);

        await Router(claude, "anthropic").SendAsync(open, "legacy-key", prompt, default);
        var sent = Schema(anthropicBodies[0]);
        Assert.False(HasNumericMaxItems(sent));
        Assert.Equal("integer", sent.GetProperty("properties").GetProperty("maxItems").GetProperty("type").GetString());
        var item = sent.GetProperty("properties").GetProperty("claims").GetProperty("items").GetProperty("properties");
        Assert.False(item.GetProperty("size").TryGetProperty("type", out _));
        Assert.Equal(3, item.GetProperty("size").GetProperty("enum").GetArrayLength());
        Assert.Equal("string", item.GetProperty("color").GetProperty("type").GetString());
        Assert.Equal(2, item.GetProperty("note").GetProperty("type").GetArrayLength());
        Assert.Equal(0, openAi.Count);

        await Router(claude, "openai").SendAsync(open, "legacy-key", prompt, default);
        Assert.Equal(JsonSerializer.Serialize(schema),
            openAiBodies[0].GetProperty("text").GetProperty("format").GetProperty("schema").GetRawText());
        Assert.Equal(1, anthropic.Count);
    }

    private static bool HasNumericMaxItems(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.Object => node.EnumerateObject().Any(p =>
            (p.Name == "maxItems" && p.Value.ValueKind == JsonValueKind.Number) || HasNumericMaxItems(p.Value)),
        JsonValueKind.Array => node.EnumerateArray().Any(HasNumericMaxItems),
        _ => false
    };

    [Fact]
    public async Task CancellationNeverStartsFallback()
    {
        using var caller = new CancellationTokenSource();
        var first = new Handler((_, _) =>
        {
            caller.Cancel();
            throw new OperationCanceledException(caller.Token);
        });
        var second = new Handler((_, _) => throw new HttpRequestException());
        using var open = second.Client();
        using var claude = first.Client();
        var preview = new SentinelNotificationPreviewGenerator(open, Options.Create(new OpenAIOptions { ApiKey = "legacy" }),
            Router(claude, "anthropic", "openai"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preview.GenerateAsync(Summary, caller.Token));
        Assert.Equal(0, second.Count);
    }

    [Theory]
    [InlineData(400, "Your credit balance is too low to access the Anthropic API.", true)]
    [InlineData(529, "Overloaded", false)]
    public async Task HelperCallsKeepTheCreditNotice(int status, string message, bool noticed)
    {
        var refused = true;
        var claude = new Handler((_, _) => refused
            ? new((HttpStatusCode)status) { Content = JsonContent.Create(new { type = "error", error = new { type = "invalid_request_error", message } }) }
            : Message("ok"));
        var openAi = new Handler((_, _) => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { output_text = "ok" }) });
        using var claudeHttp = claude.Client();
        using var openHttp = openAi.Client();
        var credit = new ProviderCreditState(Options.Create(new AiProviderOptions { DefaultProvider = "anthropic", FallbackProvider = "openai" }));
        var router = Router(claudeHttp, "anthropic", "openai", credit: credit);
        var prompt = new AuxiliaryPrompt("policy", "test", 50, "gpt-mock", "low");

        await router.SendAsync(openHttp, "open-key", prompt, default);
        Assert.Equal(1, openAi.Count);
        Assert.Equal(noticed ? new ProviderCreditNotice("anthropic", "openai") : null, credit.Notice);
        refused = false;
        await router.SendAsync(openHttp, "open-key", prompt, default);
        Assert.Equal(1, openAi.Count);
        Assert.Null(credit.Notice);
    }

    private static string UserInput(JsonElement body) =>
        body.GetProperty("messages")[0].GetProperty("content").GetString()!;
    private static JsonElement Schema(JsonElement body) =>
        body.GetProperty("output_config").GetProperty("format").GetProperty("schema");

    private static AuxiliaryModelClient Router(HttpClient claude, string primary, string? fallback = null, string model = "claude-haiku-5-5",
        ProviderCreditState? credit = null) =>
        new(claude, Options.Create(new AiProviderOptions { DefaultProvider = primary, FallbackProvider = fallback }),
            Options.Create(new AnthropicOptions { ApiKey = "claude-key", UtilityModel = model }), credit);

    private static HttpResponseMessage Message(string text, string reason = "end_turn") => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new
        {
            stop_reason = reason, content = new object[] { new { type = "thinking", thinking = "ignore" }, new { type = "text", text } },
            usage = new { input_tokens = 10, cache_read_input_tokens = 7, cache_creation_input_tokens = 2, output_tokens = 5 }
        })
    };

    private sealed class Handler(Func<HttpRequestMessage, JsonElement, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Count { get; private set; }
        internal HttpClient Client() => new(this) { BaseAddress = new Uri("https://example.invalid") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            var body = await request.Content!.ReadAsStringAsync(ct);
            return respond(request, JsonSerializer.Deserialize<JsonElement>(body));
        }
    }
}
