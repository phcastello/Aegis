using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Aegis.Application.Sentinels;

namespace Aegis.Infrastructure.Sentinels;

public sealed record TechnologyNewsArticle(string Publisher, string OriginGroup, string Url, DateTimeOffset PublishedAt,
    string Title, string Excerpt, string? Attribution = null)
{
    internal const string PassageBreak = " … ";
}

public interface ITechnologyNewsFeedReader
{
    Task<IReadOnlyList<TechnologyNewsArticle>> ReadAsync(DateTimeOffset now, CancellationToken ct);
}

public sealed partial class TechnologyNewsFeedReader(HttpClient http) : ITechnologyNewsFeedReader
{
    private const int MaximumFeedBytes = 2 * 1024 * 1024;
    private const int MaximumArticlesPerFeed = 8;
    private const int MaximumInputCharacters = 24_000;
    internal const int MaximumExcerptCharacters = 860;
    private static readonly TimeSpan ArticleAge = TimeSpan.FromHours(48);
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";
    private static readonly XNamespace DublinCore = "http://purl.org/dc/elements/1.1/";

    private sealed record Feed(string Publisher, string OriginGroup, Uri Url, string ArticleHost);
    private sealed record Entry(string? Title, string? Link, string? Published, string? Description, string? Body,
        string? Source, string? Author);

    private static readonly Feed[] Feeds =
    [
        new("Ars Technica", "conde-nast", new("https://feeds.arstechnica.com/arstechnica/index"), "arstechnica.com"),
        // The Register's public headlines.atom redirects to this publisher-owned RSS endpoint.
        new("The Register", "situation-publishing", new("https://api.theregister.com/api/v1/article?orderBy=published&site_id=2&remapper=rss&content=node"), "theregister.com"),
        new("Tom's Hardware", "future", new("https://www.tomshardware.com/feeds/tag/tech-industry"), "tomshardware.com"),
        new("The Verge", "vox-media", new("https://www.theverge.com/rss/ai-artificial-intelligence/index.xml"), "theverge.com"),
        new("TechCrunch", "regent", new("https://techcrunch.com/category/artificial-intelligence/feed/"), "techcrunch.com"),
        new("MIT Technology Review", "mit", new("https://www.technologyreview.com/topic/artificial-intelligence/feed/"), "technologyreview.com"),
        new("IEEE Spectrum", "ieee", new("https://spectrum.ieee.org/feeds/topic/semiconductors.rss"), "spectrum.ieee.org"),
        new("AMD", "amd", new("https://ir.amd.com/news-events/press-releases/rss"), "ir.amd.com"),
        new("Google DeepMind", "alphabet", new("https://deepmind.google/blog/rss.xml"), "deepmind.google"),
    ];

    private static readonly (string Marker, string Group)[] WireAttributions =
    [
        ("Reuters", "reuters"), ("Associated Press", "associated-press"), ("AP News", "associated-press"),
        ("Agence France-Presse", "afp"), ("Bloomberg", "bloomberg"), ("Business Wire", "business-wire"),
        ("PR Newswire", "pr-newswire"), ("GlobeNewswire", "globenewswire")
    ];

    public async Task<IReadOnlyList<TechnologyNewsArticle>> ReadAsync(DateTimeOffset now, CancellationToken ct)
    {
        var batches = await Task.WhenAll(Feeds.Select(feed => ReadFeedAsync(feed, now, ct)));
        if (batches.All(batch => batch is null))
            throw new SentinelSourceException("news_feeds_unavailable");

        return batches.OfType<TechnologyNewsArticle[]>().SelectMany(batch => batch)
            .OrderByDescending(article => article.PublishedAt)
            .ThenBy(article => article.Url, StringComparer.Ordinal)
            .DistinctBy(article => article.Url, StringComparer.Ordinal).ToArray();
    }

    private async Task<TechnologyNewsArticle[]?> ReadFeedAsync(Feed feed, DateTimeOffset now, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, feed.Url);
            request.Headers.UserAgent.ParseAdd("Aegis/0.10");
            request.Headers.Accept.ParseAdd("application/rss+xml");
            request.Headers.Accept.ParseAdd("application/atom+xml");
            request.Headers.Accept.ParseAdd("application/xml");
            request.Headers.Accept.ParseAdd("text/xml");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumFeedBytes)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var data = new MemoryStream();
            var buffer = new byte[16 * 1024];
            while (await stream.ReadAsync(buffer, timeout.Token) is var read && read > 0)
            {
                if (data.Length + read > MaximumFeedBytes) return null;
                data.Write(buffer, 0, read);
            }
            data.Position = 0;

            using var reader = XmlReader.Create(data, new XmlReaderSettings
            {
                Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumFeedBytes,
            });
            var xml = await XDocument.LoadAsync(reader, LoadOptions.None, timeout.Token);
            return xml.Root switch
            {
                { Name.LocalName: "rss" } rss when rss.Element("channel") is { } channel =>
                    MapArticles(channel.Elements("item").Select(ReadRss), feed, now),
                { } atom when atom.Name == Atom + "feed" =>
                    MapArticles(atom.Elements(Atom + "entry").Select(ReadAtom), feed, now),
                _ => null
            };
        }
        catch (Exception error) when (error is HttpRequestException or IOException or XmlException ||
                                      error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static Entry ReadRss(XElement item) => new(
        item.Element("title")?.Value, item.Element("link")?.Value, item.Element("pubDate")?.Value,
        item.Element("description")?.Value, item.Element(Content + "encoded")?.Value, item.Element("source")?.Value,
        item.Element(DublinCore + "creator")?.Value ?? item.Element("author")?.Value);

    private static Entry ReadAtom(XElement item) => new(
        item.Element(Atom + "title")?.Value,
        item.Elements(Atom + "link").FirstOrDefault(link => (string?)link.Attribute("rel") is null or "alternate")?.Attribute("href")?.Value,
        item.Element(Atom + "published")?.Value, item.Element(Atom + "summary")?.Value,
        item.Element(Atom + "content")?.Value, item.Element(Atom + "source")?.Element(Atom + "title")?.Value,
        item.Element(Atom + "author")?.Element(Atom + "name")?.Value);

    private static TechnologyNewsArticle[] MapArticles(IEnumerable<Entry> entries, Feed feed, DateTimeOffset now) =>
        entries.Select(entry => MapArticle(entry, feed, now)).OfType<TechnologyNewsArticle>()
            .OrderByDescending(article => article.PublishedAt)
            .ThenBy(article => article.Url, StringComparer.Ordinal)
            .DistinctBy(article => article.Url, StringComparer.Ordinal).Take(MaximumArticlesPerFeed).ToArray();

    private static TechnologyNewsArticle? MapArticle(Entry entry, Feed feed, DateTimeOffset now)
    {
        // A feed update can describe an edit to an old article, so require its publication time.
        if (entry.Published is not { Length: > 0 and <= 70 } published ||
            !ExplicitTimeZone().IsMatch(published.TrimEnd()) ||
            !DateTimeOffset.TryParse(published, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var timestamp) ||
            timestamp < now - ArticleAge || timestamp > now + ClockSkew)
            return null;

        var link = entry.Link?.Trim();
        if (link is not { Length: > 0 and <= 2_048 } ||
            link.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\') ||
            !Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath.Length == 1 || (uri.IdnHost != feed.ArticleHost && uri.IdnHost != "www." + feed.ArticleHost))
            return null;

        // The configured publishers place their article identifiers in the path.
        var url = new UriBuilder(uri) { Query = "", Fragment = "" }.Uri.AbsoluteUri;
        var title = PlainText(entry.Title, 240);
        if (title.Length == 0) return null;

        var description = PlainText(entry.Description, MaximumInputCharacters);
        var body = PlainText(entry.Body, MaximumInputCharacters);
        var excerpt = BuildExcerpt(description, body);
        var source = PlainText(entry.Source, 120);
        var author = PlainText(entry.Author, 120);
        var attribution = source.Length > 0 ? source : author.Contains('@') ? "" : author;
        var origin = WireAttributions.FirstOrDefault(wire => source.Contains(wire.Marker, StringComparison.OrdinalIgnoreCase) ||
            author.Contains(wire.Marker, StringComparison.OrdinalIgnoreCase)).Group ?? feed.OriginGroup;
        return new(feed.Publisher, origin, url, timestamp.ToUniversalTime(), title, excerpt,
            attribution.Length > 0 ? attribution : null);
    }

    private static string BuildExcerpt(string description, string body)
    {
        var article = description.Length == 0 || body.Contains(description, StringComparison.OrdinalIgnoreCase) ? body :
            body.Length == 0 ? description : description + " " + body;
        if (article.Length <= MaximumExcerptCharacters) return article;

        // Retain the lead plus literal passages that explain the change and its cost or measured result.
        const string gap = TechnologyNewsArticle.PassageBreak;
        const int openingLength = 400;
        var offsets = new[] { ExplanatoryLanguage(), LateTechnicalDetail() }
            .Select(pattern => pattern.Match(article, openingLength))
            .Where(match => match.Success).Select(match => match.Index).Order().ToList();
        if (offsets.Count == 0)
        {
            if (body.Length == 0) return Clip(article, MaximumExcerptCharacters);
            offsets.Add(Math.Max(article.Length - body.Length, article.Length / 2));
        }
        if (offsets.Count == 2 && offsets[1] - offsets[0] <= (MaximumExcerptCharacters - openingLength) / 3)
            offsets.RemoveAt(1); // A single passage covers both details.

        var excerpt = Clip(article, openingLength).TrimEnd();
        for (var i = 0; i < offsets.Count; i++)
        {
            var anchor = offsets[i];
            var lookback = Math.Min(90, anchor - openingLength);
            var sentence = article.LastIndexOf(". ", anchor, lookback, StringComparison.Ordinal);
            var start = sentence >= 0 ? sentence + 2 : Math.Max(openingLength, anchor - 48);
            if (char.IsLowSurrogate(article[start])) start++;
            var budget = (MaximumExcerptCharacters - excerpt.Length) / (offsets.Count - i) - gap.Length;
            excerpt += gap + Clip(article[start..], budget).Trim();
        }
        return excerpt;
    }

    private static string PlainText(string? value, int limit)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var markup = WebUtility.HtmlDecode(Clip(value, MaximumInputCharacters));
        var withoutMarkup = HtmlTags().Replace(markup, " ");
        var text = string.Join(' ', withoutMarkup.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Clip(text, limit).Trim();
    }

    private static string Clip(string value, int limit) => value.Length <= limit ? value :
        value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];

    [GeneratedRegex("<[^<>]*>", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTags();

    [GeneratedRegex("(?:[zZ]|GMT|UTC|[+-][0-9]{2}:?[0-9]{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitTimeZone();

    [GeneratedRegex(@"\b(?:works by|designed to|lets (?:users|developers|the)|allows? (?:users|developers|the)|enables? (?:users|developers|the)|which means|this means|so that|instead of|because|built (?:directly )?into|funciona ao|permite que|em vez de|isso significa|porque)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplanatoryLanguage();

    [GeneratedRegex(@"(?:US\$|R\$|[$€£]|\b(?:USD|BRL|EUR|GBP)\b)\s*\d|\bbenchmark\b|\bper million (?:input |output )?tokens\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LateTechnicalDetail();
}
