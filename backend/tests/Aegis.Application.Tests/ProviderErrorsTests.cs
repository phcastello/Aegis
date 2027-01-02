// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Text;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ProviderErrorsTests
{
    private const string Image = "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"messages.1.content.0.image.source.base64: image exceeds the maximum size, data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAA\"}}";
    private const string Plain = "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"tools.0.name: field required\"}}";

    [Fact]
    public void ImageTooLargeIsSaidInPlainWords()
    {
        var failure = ProviderErrors.Describe(400, Image, null);
        Assert.Equal("Uma imagem do pedido passou do limite do modelo. Corte ou reduza a imagem e anexe de novo.", failure.Message);
        Assert.Equal("invalid_request_error", failure.ErrorType);
        Assert.DoesNotContain("iVBOR", failure.Reason);
        Assert.DoesNotContain("data:", failure.Reason);
    }

    [Fact]
    public void OtherPermanentRefusalQuotesTheShortProviderMessage()
    {
        var failure = ProviderErrors.Describe(400, Plain, null);
        Assert.Equal("O modelo recusou este pedido: tools.0.name: field required. Enviar de novo igual não vai resolver.", failure.Message);
        Assert.Equal("HTTP 400: tools.0.name: field required", failure.Reason);
    }

    [Fact]
    public void PermanentRefusalWithoutBodyStillSaysItWillNotWorkAgain()
    {
        Assert.Equal("O modelo recusou este pedido: sem detalhe. Enviar de novo igual não vai resolver.",
            ProviderErrors.Describe(400, null, null).Message);
    }

    [Theory]
    [InlineData(413, "{\"error\":{\"type\":\"request_too_large\",\"message\":\"Request exceeds the maximum size\"}}", "grandes demais")]
    [InlineData(400, "{\"error\":{\"type\":\"invalid_request_error\",\"message\":\"prompt is too long: 250000 tokens > 200000 maximum\"}}", "grandes demais")]
    [InlineData(400, "{\"error\":{\"type\":\"invalid_request_error\",\"message\":\"Your credit balance is too low\"}}", "sem crédito")]
    [InlineData(401, "{\"error\":{\"type\":\"authentication_error\",\"message\":\"invalid x-api-key\"}}", "autenticação")]
    [InlineData(404, "{\"type\":\"error\",\"error\":{\"type\":\"not_found_error\",\"message\":\"model: unknown-model\"}}", "não está disponível")]
    [InlineData(400, "{\"error\":{\"type\":\"invalid_request_error\",\"message\":\"too many images in this request\"}}", "imagens demais")]
    public void RecognisedCausesGetAPlainSentence(int status, string body, string expected)
    {
        Assert.Contains(expected, ProviderErrors.Describe(status, body, null).Message);
    }

    [Theory]
    [InlineData(429, "sobrecarregado")]
    [InlineData(529, "sobrecarregado")]
    [InlineData(500, "falha temporária")]
    [InlineData(503, "falha temporária")]
    public void TemporaryFailuresSayWhatTheyAreAndThatRetryingMayHelp(int status, string expected)
    {
        var message = ProviderErrors.Describe(status, null, null).Message;
        Assert.Contains(expected, message);
        Assert.Contains("Tenta de novo", message);
        Assert.DoesNotContain("Enviar de novo igual", message);
    }

    [Fact]
    public void TimeoutSaysTheModelWasSlow()
    {
        Assert.Contains("demorou demais", ProviderErrors.Describe(new TaskCanceledException("timeout")).Message);
    }

    [Fact]
    public void UnknownFailureKeepsTheGenericSentence()
    {
        Assert.Equal(ProviderErrors.TemporaryMessage, ProviderErrors.Describe(new InvalidOperationException("boom")).Message);
    }

    [Fact]
    public void LongProviderTextIsBounded()
    {
        var text = string.Concat(Enumerable.Repeat("palavra ", 150));
        var body = "{\"error\":{\"type\":\"invalid_request_error\",\"message\":\"" + text + "\"}}";
        var failure = ProviderErrors.Describe(400, body, null);
        Assert.True(failure.Message.Length < 260, failure.Message);
        Assert.True(failure.Reason.Length < 200, failure.Reason);
    }

    [Fact]
    public async Task AnthropicRefusalReachesTheOwnerAndTheAuditWithoutTheResponseBody()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(Image, Encoding.UTF8, "application/json") });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var client = new AnthropicMessagesClient(http, Options.Create(new AnthropicOptions { ApiKey = "test-key" }), metrics);
        var error = await Assert.ThrowsAsync<LlmRequestException>(() => client.RespondWithToolsAsync(new ModelToolRequest(new("system", "pedido"), [])));
        Assert.Contains("Corte ou reduza a imagem", error.Message);
        Assert.Equal(400, error.AuditData.HttpStatusCode);
        Assert.Equal("invalid_request_error", error.AuditData.ErrorType);
        Assert.Null(error.AuditData.ResponseBody);
        Assert.False(ProviderFailure.IsTransient(error, default));
    }

    private sealed class Handler(Func<int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        private int count;
        public HttpClient Client() => new(this) { BaseAddress = new Uri("https://api.anthropic.com/") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(reply(count++));
    }
}
