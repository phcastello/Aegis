using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Sentinels;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class SentinelNotificationPreviewTests
{
    private const string Summary = "O prazo do relatório passou de 10 para 11 de dezembro às 18h.";
    private static readonly SentinelNotificationPreview Preview =
        new("Prazo do relatório mudou", "A entrega passou de 10 para 11 de dezembro às 18h.");

    [Fact]
    public async Task UsesLunaInInstantModeWithOnlyTheValidatedSummary()
    {
        using var client = new HttpClient(new Handler(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/responses", request.RequestUri!.AbsolutePath);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = document.RootElement;
            Assert.Equal("gpt-6-luna", body.GetProperty("model").GetString());
            Assert.Equal("none", body.GetProperty("reasoning").GetProperty("effort").GetString());
            Assert.False(body.GetProperty("store").GetBoolean());
            Assert.False(body.TryGetProperty("tools", out _));
            var input = body.GetProperty("input").EnumerateArray().ToArray();
            Assert.Collection(input,
                item =>
                {
                    Assert.Equal("developer", item.GetProperty("role").GetString());
                    Assert.Contains("tom neutro, reservado e sem emoção", item.GetProperty("content").GetString());
                },
                item =>
                {
                    Assert.Equal("user", item.GetProperty("role").GetString());
                    Assert.Equal(Summary, item.GetProperty("content").GetString());
                });
            return ModelResponse("completed", """{"title":"Prazo do relatório mudou","body":"A entrega passou de 10 para 11 de dezembro às 18h!"}""");
        })) { BaseAddress = new Uri("https://example.invalid") };
        var generator = new SentinelNotificationPreviewGenerator(client, Options.Create(new OpenAIOptions { ApiKey = "synthetic" }));

        Assert.Equal(Preview, await generator.GenerateAsync(Summary, default));
    }

    [Theory]
    [InlineData("incomplete", "{\"title\":\"Prazo mudou\",\"body\":\"A entrega passou de 10 para 11 às 18h.\"}")]
    [InlineData("completed", "{\"title\":\"Prazo mudou\",\"body\":\"A entrega passou de 10 para 13 às 18h.\"}")]
    [InlineData("completed", "{\"title\":\"Prazo mudou\",\"body\":\"A entrega passou de 11 para 10 às 18h.\"}")]
    [InlineData("completed", "{\"title\":\"Prazo de 11 para 10\",\"body\":\"A entrega passou de 10 para 11 às 18h.\"}")]
    [InlineData("completed", "{\"title\":\"Prazo mudou\",\"body\":\"A entrega passou para 11.\"}")]
    [InlineData("completed", "{\"title\":\"Prazo mudou\",\"body\":\"Entrega de 10 para 11 às 18h. https://example.invalid\"}")]
    [InlineData("completed", "{\"title\":\"Prazo mudou\",\"body\":\"Entrega de 10 para 11 às 18h.\",\"extra\":true}")]
    public async Task InvalidOutputLeavesTheVerifiedSummaryAvailable(string state, string output)
    {
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(ModelResponse(state, output))))
        { BaseAddress = new Uri("https://example.invalid") };
        var generator = new SentinelNotificationPreviewGenerator(client, Options.Create(new OpenAIOptions { ApiKey = "synthetic" }));

        Assert.Null(await generator.GenerateAsync(Summary, default));
        Assert.Equal(Summary, SentinelNotificationPreview.FromSummary(Summary).Body);
    }

    [Fact]
    public async Task UnavailableModelDoesNotRequireRetryToProduceAPreview()
    {
        using var client = new HttpClient(new Handler((_, _) => throw new HttpRequestException("synthetic failure")))
        { BaseAddress = new Uri("https://example.invalid") };
        var generator = new SentinelNotificationPreviewGenerator(client, Options.Create(new OpenAIOptions { ApiKey = "synthetic" }));

        Assert.Null(await generator.GenerateAsync(Summary, default));
        Assert.Equal(Summary, SentinelNotificationPreview.FromSummary(Summary).Body);
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        using var caller = new CancellationTokenSource();
        using var client = new HttpClient(new Handler((_, ct) =>
        {
            caller.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ModelResponse("completed", "unused"));
        })) { BaseAddress = new Uri("https://example.invalid") };
        var generator = new SentinelNotificationPreviewGenerator(client, Options.Create(new OpenAIOptions { ApiKey = "synthetic" }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.GenerateAsync(Summary, caller.Token));
    }

    [Fact]
    public void LongFallbackPreservesTheDeadlineAndOmitsMarkupAndLinks()
    {
        const string Context = "O relatório consolidado é o documento que reúne os resultados das reuniões, os comprovantes revisados pela equipe, as conclusões da análise, as assinaturas dos responsáveis e a lista de anexos que precisam acompanhar o envio.";
        const string Deadline = "A entrega passou de 10 para 11 de dezembro às 18h.";
        var fallback = SentinelNotificationPreview.FromSummary($"{Context}\n\n`{Deadline}` https://example.invalid");

        Assert.Equal($"{Context} {Deadline}", fallback.Body);
        Assert.True(fallback.Body.Length > 160);
        Assert.Equal(fallback, SentinelNotificationPreview.ReadMetadata(fallback.ToMetadataJson()));
    }

    [Fact]
    public void OnlyReadsValidatedMetadataForThisVersion()
    {
        Assert.Equal(Preview, SentinelNotificationPreview.ReadMetadata(Preview.ToMetadataJson()));
        Assert.Null(SentinelNotificationPreview.ReadMetadata("""{"status":"completed","preview":{"title":"Prazo mudou","body":"Entrega amanhã"}}"""));
        Assert.Null(SentinelNotificationPreview.ReadMetadata((Preview with { Title = new string('t', 56) }).ToMetadataJson()));
        Assert.Null(SentinelNotificationPreview.ReadMetadata("[]"));
    }

    private static HttpResponseMessage ModelResponse(string state, string text) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { status = state, output = new[] {
            new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } }
        } })
    };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> react) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => react(request, cancellationToken);
    }
}
