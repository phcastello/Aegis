// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Tools;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class PublicPageReadToolTests
{
    private const string Url = "https://example.org/produto?id=1";

    [Fact]
    public async Task RefusesUrlWithoutFailedProviderFetchThisTurn()
    {
        var reader = new FakeReader();
        var context = NewContext();

        var result = await new PublicPageReadTool(reader).ExecuteAsync(Arguments(Url), context);

        Assert.False(result.Success);
        Assert.Equal("url_not_failed_fetch", result.ErrorCode);
        Assert.Contains("Leia-a pelo provedor; se falhar, chame esta ferramenta de novo com a mesma URL.", result.Content);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task RefusesUrlWhoseProviderFetchSucceeded()
    {
        var reader = new FakeReader();
        var context = NewContext();
        context.FailedFetchUrls.AddRange(PublicPageReadTool.FailedFetchUrls([OpenPage(Url, "completed")]));

        var result = await new PublicPageReadTool(reader).ExecuteAsync(Arguments(Url), context);

        Assert.Equal("url_not_failed_fetch", result.ErrorCode);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task AcceptsUrlWhoseProviderFetchFailedAndMatchesNormalizedForm()
    {
        var reader = new FakeReader();
        var context = NewContext();
        context.FailedFetchUrls.AddRange(PublicPageReadTool.FailedFetchUrls([OpenPage("HTTPS://Example.org:443/produto?id=1#preco", "failed")]));

        var result = await new PublicPageReadTool(reader).ExecuteAsync(Arguments(Url), context);

        Assert.True(result.Success);
        Assert.Equal(new Uri(Url), Assert.Single(reader.Calls));
        using var json = JsonDocument.Parse(result.Content);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("Texto da página", json.RootElement.GetProperty("text").GetString());
        Assert.Contains("não confiável", json.RootElement.GetProperty("conteudo").GetString());
        var read = Assert.Single(context.PageReads);
        Assert.Equal("completed", read.GetProperty("status").GetString());
        Assert.Equal("open_page", read.GetProperty("action").GetProperty("type").GetString());
    }

    [Fact]
    public async Task FailureListDoesNotLeakAcrossTurns()
    {
        var reader = new FakeReader();
        var previousTurn = NewContext();
        previousTurn.FailedFetchUrls.AddRange(PublicPageReadTool.FailedFetchUrls([OpenPage(Url, "failed")]));

        var result = await new PublicPageReadTool(reader).ExecuteAsync(Arguments(Url), NewContext());

        Assert.Equal("url_not_failed_fetch", result.ErrorCode);
        Assert.Empty(reader.Calls);
    }

    [Theory]
    [InlineData("não é uma url")]
    [InlineData("/relativo/caminho")]
    public async Task RejectsInvalidUrlBeforeGate(string url)
    {
        var reader = new FakeReader();

        var result = await new PublicPageReadTool(reader).ExecuteAsync(Arguments(url), NewContext());

        Assert.Equal("invalid_url", result.ErrorCode);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task MapsReaderRefusalToItsErrorCode()
    {
        var reader = new FakeReader(new PublicPageException("blocked_destination"));
        var context = NewContext();
        context.FailedFetchUrls.Add(Url);

        var result = await new PublicPageReadTool(reader).ExecuteAsync(Arguments(Url), context);

        Assert.False(result.Success);
        Assert.Equal("blocked_destination", result.ErrorCode);
        Assert.Empty(context.PageReads);
    }

    [Theory]
    [InlineData("HTTPS://Example.org:443/a#b", "https://example.org/a")]
    [InlineData("http://Example.org:80/", "http://example.org/")]
    [InlineData("https://example.org/a?x=1#frag", "https://example.org/a?x=1")]
    public void NormalizesCaseDefaultPortAndFragment(string input, string expected) =>
        Assert.Equal(expected, PublicPageReadTool.NormalizeUrl(input));

    [Fact]
    public void OffersShortDescriptionWithTheGateCondition()
    {
        var tool = new PublicPageReadTool(new FakeReader());

        Assert.Equal("read_public_page", tool.Name);
        Assert.Contains("Quando essa leitura falhar, chame esta ferramenta com a mesma URL", tool.Description);
        Assert.True(tool.Description.Length <= 260);
    }

    private static ToolExecutionContext NewContext() => new(Guid.NewGuid(), Guid.NewGuid(), "pedido");

    private static JsonElement Arguments(string url) => JsonSerializer.SerializeToElement(new { url });

    private static JsonElement OpenPage(string url, string status) => JsonSerializer.SerializeToElement(new
    {
        id = "ws_1", type = "web_search_call", status, action = new { type = "open_page", url }
    });

    private sealed class FakeReader(Exception? failure = null) : IPublicPageReader
    {
        public List<Uri> Calls { get; } = [];

        public Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken)
        {
            Calls.Add(url);
            if (failure is not null) throw failure;
            return Task.FromResult(new PublicPageResult(url, "Título", "Texto da página", false));
        }
    }
}
