// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Aegis.Application.Tools;
using Aegis.Infrastructure.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class PublicPageReaderTests
{
    private const string PublicHost = "public.example.org";
    private const string HtmlDocument = "<html><head><title>Produto &amp; preço</title><style>p{color:red}</style></head>" +
        "<body><script>alert(1)</script><p>R$&nbsp;10&eacute;</p><div>Linha</div></body></html>";

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://public.example.org/arquivo")]
    [InlineData("http://user:secret@public.example.org/")]
    [InlineData("http://public.example.org:8080/")]
    [InlineData("https://public.example.org:8443/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://[fc00::1]/")]
    [InlineData("https://[::ffff:127.0.0.1]/")]
    [InlineData("https://10.0.0.1/")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("http://2130706433/")]
    [InlineData("http://0x7f.1/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://0/")]
    [InlineData("http://127.0.0.1./")]
    [InlineData("http://localhost./")]
    [InlineData("http://[fe80::1%25eth0]/")]
    [InlineData("http://[::ffff:7f00:1]/")]
    public async Task RejectsDestinationsBeforeAnyRequest(string url)
    {
        using var handler = new ScriptedHandler(_ => Html());

        await Assert.ThrowsAsync<PublicPageException>(() => Reader(handler).ReadAsync(new Uri(url), default));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task PinnedHandlerRefusesToDialNonPublicTargets()
    {
        using var handler = ResearchFaviconNetwork.CreateHandler();
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://127.0.0.1/"));
    }

    [Fact]
    public async Task RejectsUrlLongerThanTheLimit()
    {
        using var handler = new ScriptedHandler(_ => Html());
        var url = new Uri("https://public.example.org/" + new string('a', 2100));

        var error = await Assert.ThrowsAsync<PublicPageException>(() => Reader(handler).ReadAsync(url, default));

        Assert.Equal("blocked_destination", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.5.4")]
    [InlineData("192.168.1.9")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.1.1")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task RejectsHostnameResolvingToNonPublicAddress(string address)
    {
        using var handler = new ScriptedHandler(_ => Html());

        var error = await Assert.ThrowsAsync<PublicPageException>(() =>
            Reader(handler, [IPAddress.Parse(address)]).ReadAsync(new Uri("https://public.example.org/"), default));

        Assert.Equal("blocked_destination", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task RejectsWhenAnyResolvedAddressIsNotPublic()
    {
        using var handler = new ScriptedHandler(_ => Html());

        var error = await Assert.ThrowsAsync<PublicPageException>(() =>
            Reader(handler, [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.1")])
                .ReadAsync(new Uri("https://public.example.org/"), default));

        Assert.Equal("blocked_destination", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ReadsPublicPageWithBrazilianHeadersAndNoCookies()
    {
        using var handler = new ScriptedHandler(_ => Html());

        var result = await Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/"), default);

        Assert.Equal(new Uri("https://public.example.org/"), result.FinalUrl);
        var request = Assert.Single(handler.Headers);
        Assert.Contains("pt-BR", request.AcceptLanguage.ToString());
        Assert.False(string.IsNullOrWhiteSpace(request.UserAgent.ToString()));
        Assert.False(request.Contains("Cookie"));
    }

    [Fact]
    public async Task RejectsRedirectToNonPublicAddressAtHopValidation()
    {
        using var handler = new ScriptedHandler(_ => Redirect("https://internal.example.org/"));

        var error = await Assert.ThrowsAsync<PublicPageException>(() =>
            Reader(handler, [IPAddress.Parse("8.8.8.8")], ("internal.example.org", "192.168.1.1"))
                .ReadAsync(new Uri("https://public.example.org/"), default));

        Assert.Equal("blocked_destination", error.Code);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task StopsAfterThreeRedirects()
    {
        using var handler = new ScriptedHandler(_ => Redirect("https://public.example.org/next"));

        var error = await Assert.ThrowsAsync<PublicPageException>(() =>
            Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/"), default));

        Assert.Equal("too_many_redirects", error.Code);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task FollowsUpToThreeRedirectsAndReportsFinalUrl()
    {
        var hops = new Queue<string>(["https://public.example.org/b", "https://public.example.org/c", "https://public.example.org/d"]);
        using var handler = new ScriptedHandler(_ => hops.Count > 0 ? Redirect(hops.Dequeue()) : Html());

        var result = await Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/a"), default);

        Assert.Equal(new Uri("https://public.example.org/d"), result.FinalUrl);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task StopsReadingAtBodyCapAndMarksTruncated()
    {
        // Whitespace collapses, so only the byte cap (not the text cap) can truncate this page.
        var body = "inicio" + new string(' ', 2 * 1024 * 1024) + "fim";
        using var handler = new ScriptedHandler(_ => Text(body, "text/plain"));

        var result = await Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/"), default);

        Assert.True(result.Truncated);
        Assert.StartsWith("inicio", result.Text);
        Assert.DoesNotContain("fim", result.Text);
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/png")]
    [InlineData(null)]
    public async Task RejectsUnsupportedOrMissingContentType(string? contentType)
    {
        using var handler = new ScriptedHandler(_ => Text("conteúdo", contentType));

        var error = await Assert.ThrowsAsync<PublicPageException>(() =>
            Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/"), default));

        Assert.Equal("unsupported_content_type", error.Code);
    }

    [Fact]
    public async Task ConvertsHtmlToReadableTextAndKeepsTitle()
    {
        using var handler = new ScriptedHandler(_ => Text(HtmlDocument, "text/html"));

        var result = await Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/"), default);

        Assert.Equal("Produto & preço", result.Title);
        Assert.Contains("R$ 10é", result.Text);
        Assert.Contains("Linha", result.Text);
        Assert.Contains("\n", result.Text);
        Assert.DoesNotContain("alert", result.Text);
        Assert.DoesNotContain("color:red", result.Text);
        Assert.DoesNotContain("Produto", result.Text);
        Assert.DoesNotContain("<", result.Text);
        Assert.False(result.Truncated);
    }

    [Fact]
    public async Task TruncatesLongTextWithMarker()
    {
        using var handler = new ScriptedHandler(_ => Text(new string('x', 25_000), "text/plain"));

        var result = await Reader(handler, [IPAddress.Parse("8.8.8.8")]).ReadAsync(new Uri("https://public.example.org/"), default);

        Assert.True(result.Truncated);
        Assert.Equal(20_000 + " [texto truncado]".Length, result.Text.Length);
        Assert.EndsWith(" [texto truncado]", result.Text);
    }

    private static PublicPageReader Reader(HttpMessageHandler handler, IPAddress[]? addresses = null,
        params (string Host, string Address)[] overrides) =>
        new(new HttpClient(handler), NullLogger<PublicPageReader>.Instance, (host, _) =>
        {
            var match = overrides.Where(item => item.Host == host).Select(item => IPAddress.Parse(item.Address)).ToArray();
            return Task.FromResult(match.Length > 0 ? match : addresses ?? []);
        });

    private static HttpResponseMessage Html() => Text(HtmlDocument, "text/html; charset=utf-8");

    private static HttpResponseMessage Text(string body, string? contentType)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        if (contentType is not null) response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return response;
    }

    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(location) }
    };

    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public List<HttpRequestHeaders> Headers { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Headers.Add(request.Headers);
            return Task.FromResult(respond(request));
        }
    }
}
