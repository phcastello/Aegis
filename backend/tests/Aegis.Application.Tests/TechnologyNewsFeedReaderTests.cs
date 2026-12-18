// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
            },
            article =>
            {
                Assert.Equal("Ars Technica", article.Publisher);
                // The origin is the feed's own group: a wire credit in the entry does not change it.
                Assert.Equal("conde-nast", article.OriginGroup);
                Assert.Equal("https://arstechnica.com/tech/a", article.Url);
                Assert.Equal("Synthetic hardware & research", article.Title);
                Assert.Equal("More & better.", article.Excerpt);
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
        Assert.Equal(18, requested.Count);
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
            return Xml(Rss([.. Enumerable.Range(1, 20).Reverse().Select(item => RssItem(
                "Synthetic chip story " + item,
                $"https://{articleHost}/tech/chips/{item}",
                Rfc(Now.AddMinutes(-item)),
                "<p>Short summary.</p>",
                "<p>Contains verified release details. " + new string('m', 30_000) + "</p>"))]));
        });

        var articles = await new TechnologyNewsFeedReader(client).ReadAsync(Now, default);
        // Eighteen feeds keep their sixteen newest entries each.
        Assert.Equal(18 * 16, articles.Count);
        Assert.All(articles.GroupBy(article => article.Publisher), group => Assert.Equal(16, group.Count()));
        Assert.All(articles, article =>
        {
            Assert.Contains("Contains verified release details.", article.Excerpt);
            Assert.DoesNotContain('<', article.Excerpt);
            Assert.True(article.Excerpt.Length <= 860);
            Assert.True(article.PublishedAt >= Now.AddMinutes(-16));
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

    [Fact]
    public async Task ReportsAllSourcesDownAndKeepsCancellation()
    {
        using var client = Client(_ => new(HttpStatusCode.ServiceUnavailable));
        var reader = new TechnologyNewsFeedReader(client);
        var failure = await Assert.ThrowsAsync<SentinelSourceException>(() => reader.ReadAsync(Now, default));
        Assert.Equal("feeds_unavailable", failure.Code);

        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(Now, stopped.Token));
    }

    [Fact]
    public async Task ParsesTrimmedSamplesOfTheOfficialFeedsAndNamesTheirOrganization()
    {
        var fresh = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        using var client = Client(uri => uri.Host switch
        {
            "openai.com" => Xml(OpenAiSample),
            "www.microsoft.com" => Xml(MicrosoftResearchSample),
            "blogs.nvidia.com" => Xml(NvidiaSample),
            "huggingface.co" => Xml(HuggingFaceSample),
            "about.fb.com" => Xml(MetaSample),
            "feeds.arstechnica.com" => Xml(Rss(RssItem("Editorial check", "https://arstechnica.com/tech/editorial-check", Rfc(fresh)))),
            _ => new(HttpStatusCode.NotFound),
        });

        var articles = (await new TechnologyNewsFeedReader(client).ReadAsync(fresh, default)).ToDictionary(article => article.Url);

        var openAi = articles["https://openai.com/business/customer-stories/deutsche-telekom-iaw"];
        Assert.Equal(("OpenAI", "openai", "OpenAI"), (openAi.Publisher, openAi.OriginGroup, openAi.Organization));
        var research = articles["https://www.microsoft.com/en-us/research/blog/small-model-edits-can-remove-ai-refusal-behavior-but-a-training-based-defense-persists/"];
        Assert.Equal(("Microsoft Research", "microsoft-research", "Microsoft"),
            (research.Publisher, research.OriginGroup, research.Organization));
        var nvidia = articles["https://blogs.nvidia.com/blog/investing-when-models-keep-getting-better/"];
        Assert.Equal(("NVIDIA", "nvidia", "NVIDIA"), (nvidia.Publisher, nvidia.OriginGroup, nvidia.Organization));
        var huggingFace = articles["https://huggingface.co/blog/tokenizers-v1-release"];
        Assert.Equal(("Hugging Face", "hugging-face", "Hugging Face"),
            (huggingFace.Publisher, huggingFace.OriginGroup, huggingFace.Organization));
        // The first sample item is stamped after the fixed clock, so the second one is the fresh article.
        var meta = articles["https://about.fb.com/news/2026/12/disrupting-the-connectivity-behind-myanmar-based-scam-center/"];
        Assert.Equal(("Meta", "meta", "Meta"), (meta.Publisher, meta.OriginGroup, meta.Organization));
        // The memo is stamped 20 minutes after the fixed clock, beyond the five-minute skew allowance.
        Assert.DoesNotContain(articles.Keys, url => url.Contains("memo", StringComparison.Ordinal));
        Assert.Null(articles["https://arstechnica.com/tech/editorial-check"].Organization);
    }

    // Trimmed from the saved feed samples of 2026-12-16: channel head and the first item(s), bodies cut.
    private const string OpenAiSample = """
        <?xml version="1.0" encoding="UTF-8"?><rss xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:atom="http://www.w3.org/2005/Atom" version="2.0">
            <channel>
                <title><![CDATA[OpenAI News]]></title>
                <link>https://openai.com/news</link>
                <item>
                    <title><![CDATA[How Deutsche Telekom turns conversation into connection]]></title>
                    <description><![CDATA[<p>Discover how Deutsche Telekom uses OpenAI models and Codex to build real-time AI translation into phone calls.</p>]]></description>
                    <link>https://openai.com/business/customer-stories/deutsche-telekom-iaw</link>
                    <guid isPermaLink="true">https://openai.com/business/customer-stories/deutsche-telekom-iaw</guid>
                    <pubDate>Wed, 16 Dec 2026 00:00:00 GMT</pubDate>
                </item>
            </channel>
        </rss>
        """;

    private const string MicrosoftResearchSample = """
        <?xml version="1.0" encoding="UTF-8"?><rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:atom="http://www.w3.org/2005/Atom">
        <channel>
            <title>Microsoft Research</title>
            <link>https://www.microsoft.com/en-us/research/</link>
            <item>
                <title>Small model edits can remove AI refusal behavior, but a training-based defense persists</title>
                <link>https://www.microsoft.com/en-us/research/blog/small-model-edits-can-remove-ai-refusal-behavior-but-a-training-based-defense-persists/</link>
                <dc:creator><![CDATA[Mark Russinovich]]></dc:creator>
                <pubDate>Mon, 14 Dec 2026 17:01:03 +0000</pubDate>
                <category><![CDATA[Research Blog]]></category>
                <guid isPermaLink="false">https://www.microsoft.com/en-us/research/?p=1194866</guid>
                <description><![CDATA[<p>The ability to avoid giving actionable answers to harmful requests is important for AI safety.</p>]]></description>
            </item>
        </channel>
        </rss>
        """;

    private const string NvidiaSample = """
        <?xml version="1.0" encoding="UTF-8"?><rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/">
        <channel>
            <title>NVIDIA Blog</title>
            <link>https://blogs.nvidia.com/</link>
            <item>
                <title>What Should Companies Invest in When AI Models Keep Getting Better?</title>
                <link>https://blogs.nvidia.com/blog/investing-when-models-keep-getting-better/</link>
                <dc:creator><![CDATA[Joey Conway]]></dc:creator>
                <pubDate>Mon, 14 Dec 2026 17:00:57 +0000</pubDate>
                <category><![CDATA[AI]]></category>
                <description><![CDATA[<p>This post is part of the Nemotron Labs blog series on open models.</p>]]></description>
            </item>
        </channel>
        </rss>
        """;

    private const string HuggingFaceSample = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom">
         <channel>
          <atom:link href="https://huggingface.co/blog/feed.xml" rel="self" type="application/rss+xml"/>
          <title>Hugging Face - Blog</title>
          <link>https://huggingface.co/blog</link>
          <description>The Hugging Face blog</description>
          <item>
           <title>Hugging Face Memo Series</title>
           <pubDate>Wed, 16 Dec 2026 12:20:44 GMT</pubDate>
           <link>https://huggingface.co/blog/huggingface/hugging-face-memo-series-security</link>
           <guid isPermaLink="false">https://huggingface.co/blog/huggingface/hugging-face-memo-series-security</guid>
          </item>
          <item>
           <title>tokenizers v1.0.0: Faster. Correct. Everywhere.</title>
           <pubDate>Wed, 16 Dec 2026 00:00:00 GMT</pubDate>
           <link>https://huggingface.co/blog/tokenizers-v1-release</link>
           <guid isPermaLink="true">https://huggingface.co/blog/tokenizers-v1-release</guid>
          </item>
         </channel>
        </rss>
        """;

    // Trimmed from the Meta newsroom feed of 2026-12-18: channel head and the first two items, descriptions cut.
    private const string MetaSample = """
        <?xml version="1.0" encoding="UTF-8"?><rss version="2.0">
        <channel>
        <title>Meta Newsroom</title>
        <link>https://about.fb.com/news/</link>
        <item><title><![CDATA[Introducing the Strongest Standard for Teens on Instagram and Facebook — And Asking Our Peers to Join Us]]></title><link>https://about.fb.com/news/2026/12/introducing-strongest-standard-teens-instagram-and-facebook/</link><guid isPermaLink="true">https://about.fb.com/news/2026/12/introducing-strongest-standard-teens-instagram-and-facebook/</guid><pubDate>Wed, 16 Dec 2026 13:30:06 +0000</pubDate><description><![CDATA[<div><img width="890" height="501" src="https://about.fb.com/wp-content/uploads/2026/12/Rolling-out-our-strongest-teen-protections-on-Instagram-and-Facebook_Thu]]></description></item>
        <item><title><![CDATA[Disrupting the Connectivity Behind Myanmar-Based Scam Centers]]></title><link>https://about.fb.com/news/2026/12/disrupting-the-connectivity-behind-myanmar-based-scam-center/</link><guid isPermaLink="true">https://about.fb.com/news/2026/12/disrupting-the-connectivity-behind-myanmar-based-scam-center/</guid><pubDate>Wed, 16 Dec 2026 11:00:12 +0000</pubDate><description><![CDATA[<div><img width="890" height="501" src="https://about.fb.com/wp-content/uploads/2026/12/Disrupting-the-Connectivity-Behind-Myanmar-Based-Scam-Centers_Header.jpg]]></description></item>
        </channel>
        </rss>
        """;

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
