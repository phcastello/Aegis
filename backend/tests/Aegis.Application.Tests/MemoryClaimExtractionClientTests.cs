// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Infrastructure.Memory;
using Xunit;
namespace Aegis.Application.Tests;
public sealed class MemoryClaimExtractionClientTests
{
    [Fact]
    public async Task ClaimRequestUsesTheClaimSchemaOwnerNameAndStoreFalse()
    {
        var handler = new CaptureHandler("{\"claims\":[]}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAiMemoryClaimExtractionClient(http,
            new MemoryAutomaticOptions { ApiKey = "test_key", Model = "fake_extractor", OwnerName = "Teodora" }, metrics);
        var messageId = Guid.NewGuid();
        var input = new MemoryClaimExtractionInput("Teodora", messageId, "Trabalhei no projeto Farol.",
            new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), [], [], []);
        var output = await client.ExtractAsync(input, default);
        Assert.Empty(output.Claims);
        Assert.Equal("/v1/responses", handler.Path);
        using var payload = JsonDocument.Parse(handler.Body!);
        var root = payload.RootElement;
        Assert.False(root.GetProperty("store").GetBoolean());
        // The context may be embedded as an escaped string, so the checks are on names and values only.
        // Thinking counts as output: a small limit would cut the JSON.
        Assert.True(root.GetProperty("max_output_tokens").GetInt32() >= 8000);
        // Something done little by little has one claim that grows, even when the progress comes inside a question.
        Assert.Contains("andamento", handler.Body);
        Assert.Contains("ownerName", handler.Body);
        Assert.Contains("Teodora", handler.Body);
        Assert.Contains(messageId.ToString(), handler.Body);
        Assert.Contains("quoteMessage", handler.Body);
        Assert.Contains("effects", handler.Body);
        Assert.DoesNotContain("existingMemoryRef", handler.Body);
    }

    [Fact]
    public async Task ClaimResponseIsParsedIntoProposals()
    {
        var response = """
            {"claims":[{"text":"Teodora trabalhou no projeto Farol.","quote":"Trabalhei no projeto Farol","operation":"new",
              "target":null,"mode":"actual","certainty":"firm","basis":"stated","reportedBy":null,"reportedVia":null,
              "condition":null,"time":{"from":null,"until":null,"text":null,"precision":"unknown"},
              "participants":[{"key":"p1","role":"sujeito","mention":"eu","name":"Teodora","kind":null,"identity":"owner",
                "entity":null,"quote":"Trabalhei","quoteMessage":"MESSAGE"}],"label":null,"effects":[]}]}
            """;
        var messageId = Guid.NewGuid();
        var handler = new CaptureHandler(response.Replace("MESSAGE", messageId.ToString()));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAiMemoryClaimExtractionClient(http,
            new MemoryAutomaticOptions { ApiKey = "test_key", Model = "fake_extractor" }, metrics);
        var output = await client.ExtractAsync(new MemoryClaimExtractionInput("Teodora", messageId, "Trabalhei no projeto Farol.",
            DateTimeOffset.UtcNow, [], [], []), default);
        var claim = Assert.Single(output.Claims);
        Assert.Equal("Teodora trabalhou no projeto Farol.", claim.Text);
        Assert.Equal("owner", claim.Participants[0].Identity);
        Assert.Equal(messageId.ToString(), claim.Participants[0].QuoteMessage);
        // The message closes the input, and the limit is the same in the instructions, the schema and the code.
        using var sent = JsonDocument.Parse(handler.Body!);
        using var context = JsonDocument.Parse(sent.RootElement.GetProperty("input")[1].GetProperty("content").GetString()!);
        Assert.Equal("current", context.RootElement.EnumerateObject().Last().Name);
        Assert.Contains($"No máximo {MemoryAutomaticOptions.MaxClaims},", OpenAiMemoryClaimExtractionClient.Policy);
        Assert.Contains($"\"maxItems\":{MemoryAutomaticOptions.MaxClaims}", handler.Body);
    }

    [Fact]
    public async Task SecondReadingIsParsedAndNeverShowsTheFirstAnswer()
    {
        var handler = new CaptureHandler("{\"references\":[{\"key\":\"p1\",\"reason\":\"r\",\"rival\":null,\"verdict\":\"clear\",\"entity\":\"e1\"}]}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAiMemoryClaimExtractionClient(http,
            new MemoryAutomaticOptions { ApiKey = "test_key", Model = "fake_extractor", OwnerName = "Teodora" }, metrics);
        var input = new MemoryClaimExtractionInput("Teodora", Guid.NewGuid(), "Falei com ela.",
            new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), [], [], []);
        var verdict = Assert.Single(await client.ReadReferencesAsync(input, [new("p1", "ela", "Falei com ela.")], default));
        Assert.Equal(("p1", "clear", "e1"), (verdict.Key, verdict.Verdict, verdict.Entity));
        Assert.DoesNotContain("identity", handler.Body);
    }

    private sealed class CaptureHandler(string structuredOutput) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public string? Path { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            Path = request.RequestUri?.AbsolutePath;
            var response = JsonSerializer.Serialize(new
            {
                status = "completed", output = new[] { new { content = new[] { new { type = "output_text", text = structuredOutput } } } },
                usage = new { input_tokens = 10, output_tokens = 2 }
            });
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
