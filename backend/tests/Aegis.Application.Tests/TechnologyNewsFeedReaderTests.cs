using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class TechnologyNewsFeedReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
    private const string Ars = "feeds.arstechnica.com";
    private const string Verge = "www.theverge.com";
    private const string Register = "api.theregister.com";

    [Fact]
    public async Task UsesPublisherFeedsAndNormalizesRssAndAtomArticles()
    {
        using var client = Client(uri => uri.Host switch
        {
            Ars => Xml(Rss(
                RssItem("Synthetic hardware &amp; research", "https://arstechnica.com/tech/a?utm_source=rss#feed",
                    "Wed, 02 Dec 2026 14:00:00 +0000", "<p>More &amp; better.</p>", publisher: "Reuters"),
                RssItem("Duplicate", "https://arstechnica.com/tech/a?from=feed", Rfc(Now.AddHours(-2))),
                RssItem("Too old", "https://arstechnica.com/tech/old", Rfc(Now.AddHours(-49))),
                RssItem("Future", "https://arstechnica.com/tech/future", Rfc(Now.AddHours(2))),
                RssItem("Imprecise date", "https://arstechnica.com/tech/no-tz", "2026-12-02T13:00:00"),
                RssItem("HTTP", "http://arstechnica.com/tech/http", Rfc(Now)),
                RssItem("Off site", "https://other.example/tech/off-site", Rfc(Now)),
                RssItem("Userinfo", "https://user@arstechnica.com/tech/userinfo", Rfc(Now)),
                RssItem("Port", "https://arstechnica.com:9000/tech/port", Rfc(Now)),
                RssItem("Homepage", "https://arstechnica.com/", Rfc(Now)))),
            Verge => Xml("""
                <feed xmlns="http://www.w3.org/2005/Atom">
                  <entry>
                    <title type="html">New &amp;lt;em&amp;gt;synthetic&amp;lt;/em&amp;gt; model</title>
                    <published>2026-12-02T09:43:00-05:00</published>
                    <updated>2026-12-02T14:44:00Z</updated>
                    <link rel="enclosure" href="https://media.example/clip"/>
                    <link rel="alternate" href="https://www.theverge.com/tech/model?utm_source=rss" />
                    <summary type="html">&lt;p&gt;Prices announced.&lt;/p&gt;</summary>
                    <content type="html">&lt;p&gt;The release costs $0.20 per million input tokens.&lt;/p&gt;</content>
                    <author><name>Example Writer</name></author>
                  </entry>
                  <entry>
                    <title>Edited article has no publication date</title>
                    <updated>2026-12-02T14:49:00Z</updated>
                    <link href="https://www.theverge.com/tech/unknown-age" />
                  </entry>
                </feed>
                """),
            _ => new(HttpStatusCode.ServiceUnavailable),
        });

        var articles = await new TechnologyNewsFeedReader(client).ReadAsync(Now, default);
        Assert.Collection(articles,
            article =>
            {
                Assert.Equal("The Verge", article.Publisher);
                Assert.Equal("vox-media", article.OriginGroup);
                Assert.Equal("https://www.theverge.com/tech/model", article.Url);
                Assert.Equal(new DateTimeOffset(2026, 12, 2, 14, 43, 0, TimeSpan.Zero), article.PublishedAt);
                Assert.Equal("New synthetic model", article.Title);
                Assert.Equal("Prices announced. The release costs $0.20 per million input tokens.", article.Excerpt);
                Assert.Equal("Example Writer", article.Attribution);
            },
            article =>
            {
                Assert.Equal("Ars Technica", article.Publisher);
                Assert.Equal("reuters", article.OriginGroup);
                Assert.Equal("https://arstechnica.com/tech/a", article.Url);
                Assert.Equal("Synthetic hardware & research", article.Title);
                Assert.Equal("More & better.", article.Excerpt);
                Assert.Equal("Reuters", article.Attribution);
            });
    }

    [Fact]
    public async Task IgnoresUnreachableOversizedOrUnsafeFeedsAndAllowsPrimaryHeadlines()
    {
        var requested = new System.Collections.Concurrent.ConcurrentBag<Uri>();
        using var client = Client(uri =>
        {
            requested.Add(uri);
            return uri.Host switch
            {
                Ars => Xml("""
                    <!DOCTYPE rss [<!ENTITY article SYSTEM "https://example.com/private">]>
                    <rss><channel><item><title>&article;</title></item></channel></rss>
                    """),
                Register => Xml(new string('x', 2 * 1024 * 1024 + 1)),
                "ir.amd.com" => Xml(Rss(RssItem("Synthetic acquisition announced",
                    "https://ir.amd.com/news-events/press-releases/detail/12/acquisition",
                    "Wed, 02 Dec 26 04:00:00 -0500"))),
                _ => throw new HttpRequestException("Disconnected"),
            };
        });

        var article = Assert.Single(await new TechnologyNewsFeedReader(client).ReadAsync(Now, default));
        Assert.Equal("AMD", article.Publisher);
        Assert.Equal("amd", article.OriginGroup);
        Assert.Equal("Synthetic acquisition announced", article.Title);
        Assert.Empty(article.Excerpt);
        Assert.Equal(9, requested.Count);
        Assert.DoesNotContain(requested, uri => uri.Host == "example.com");
    }

    [Fact]
    public async Task BoundsRecentArticlesAndCopiesOnlyShortTextExcerpts()
    {
        using var client = Client(uri =>
        {
            var articleHost = uri.Host switch
            {
                Ars => "arstechnica.com",
                Register => "www.theregister.com",
                _ => uri.Host,
            };
            return Xml(Rss([.. Enumerable.Range(1, 12).Reverse().Select(item => RssItem(
                "Synthetic chip story " + item,
                $"https://{articleHost}/tech/chips/{item}",
                Rfc(Now.AddMinutes(-item)),
                "<p>Short summary.</p>",
                "<p>Contains verified release details. " + new string('m', 30_000) + "</p>"))]));
        });

        var articles = await new TechnologyNewsFeedReader(client).ReadAsync(Now, default);
        Assert.Equal(72, articles.Count);
        Assert.All(articles.GroupBy(article => article.Publisher), group => Assert.Equal(8, group.Count()));
        Assert.All(articles, article =>
        {
            Assert.Contains("Contains verified release details.", article.Excerpt);
            Assert.DoesNotContain('<', article.Excerpt);
            Assert.True(article.Excerpt.Length <= 860);
            Assert.True(article.PublishedAt >= Now.AddMinutes(-8));
        });
    }

    [Fact]
    public async Task KeepsPricingAndBenchmarkDetailsFromLaterInAFeedEntry()
    {
        const string details = "API pricing is USD 0.20 per million input tokens. The comparison uses the same benchmark.";
        using var client = Client(uri => uri.Host == Ars ? Xml(Rss(RssItem(
            "New synthetic model", "https://arstechnica.com/tech/new", Rfc(Now),
            "The model is available now.", new string('x', 1000) + " " + details))) : new(HttpStatusCode.ServiceUnavailable));

        var article = Assert.Single(await new TechnologyNewsFeedReader(client).ReadAsync(Now, default));
        Assert.StartsWith("The model is available now.", article.Excerpt);
        Assert.Contains(details, article.Excerpt);
        Assert.True(article.Excerpt.Length <= 860);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservesALateExplanationAlongsideTheLeadAndAnyPricing(bool hasPrice)
    {
        const string lead = "A new chip is available.";
        const string explanation = "The chip works by storing the model in its circuits, so it can answer without loading the model from memory.";
        const string price = "API access costs USD 0.20 per million input tokens.";
        var background = string.Concat(Enumerable.Repeat("The reporter visited the research facility. ", 28));
        var body = $"<p>{background}</p><p>{explanation}</p><p>{background}</p>" + (hasPrice ? $"<p>{price}</p>" : "");
        using var client = Client(uri => uri.Host == Ars ? Xml(Rss(RssItem(
            "New chip", "https://arstechnica.com/tech/chip", Rfc(Now), lead, body))) : new(HttpStatusCode.ServiceUnavailable));

        var article = Assert.Single(await new TechnologyNewsFeedReader(client).ReadAsync(Now, default));
        Assert.StartsWith(lead, article.Excerpt);
        Assert.Contains(explanation, article.Excerpt);
        if (hasPrice) Assert.Contains(price, article.Excerpt);
        Assert.True(article.Excerpt.Length <= 860);
    }

    [Fact]
    public async Task ReportsAllSourcesDownAndKeepsCancellation()
    {
        using var client = Client(_ => new(HttpStatusCode.ServiceUnavailable));
        var reader = new TechnologyNewsFeedReader(client);
        var failure = await Assert.ThrowsAsync<SentinelSourceException>(() => reader.ReadAsync(Now, default));
        Assert.Equal("news_feeds_unavailable", failure.Code);

        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(Now, stopped.Token));
    }

    private static HttpClient Client(Func<Uri, HttpResponseMessage> response) => new(new Handler(response));

    private sealed class Handler(Func<Uri, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            return Task.FromResult(response(request.RequestUri));
        }
    }

    private static HttpResponseMessage Xml(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/xml") };

    private static string Rfc(DateTimeOffset date) => date.ToString("r", CultureInfo.InvariantCulture);

    private static string Rss(params XElement[] items) =>
        new XElement("rss", new XElement("channel", items)).ToString(SaveOptions.DisableFormatting);

    private static XElement RssItem(string title, string url, string date, string description = "",
        string? body = null, string? publisher = null) =>
        new("item", new XElement("title", title), new XElement("link", url),
            new XElement("pubDate", date), new XElement("description", new XCData(description)),
            body is null ? null : new XElement(XName.Get("encoded", "http://purl.org/rss/1.0/modules/content/"), new XCData(body)),
            publisher is null ? null : new XElement("source", publisher));
}
