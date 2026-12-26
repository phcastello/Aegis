// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Aegis.Application.Tools;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Chat;

/// <summary>Fetches one public page for read_public_page and one public image for attach_image. Every hop is checked before the request; the handler pins the dialed address.</summary>
public sealed class PublicPageReader(
    HttpClient http,
    ILogger<PublicPageReader> logger,
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
    TimeSpan? budget = null) : IPublicPageReader, IPublicImageReader
{
    private const int MaxRedirects = 3;
    private const int MaxBodyBytes = 2 * 1024 * 1024;
    private const int MaxImageBytes = 8 * 1024 * 1024;
    private const int MaxImages = 5;
    private const int MaxAltChars = 200;
    // shortcut: fixed text cap; the model gets at most this many characters per read.
    private const int MaxTextChars = 20000;
    private const string TruncatedMarker = " [texto truncado]";
    private const string UserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    private const string TextAccept = "text/html,application/xhtml+xml,application/xml;q=0.9,text/plain;q=0.8,application/json;q=0.7";
    private const string ImageAccept = "image/png,image/jpeg,image/webp,image/gif;q=0.9,*/*;q=0.1";
    private static readonly string[] TextTypes = ["text/html", "application/xhtml+xml", "text/plain", "application/json", "application/xml", "text/xml"];
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;
    private static readonly Regex TitleElement = new(@"<title\b[^>]*>(.*?)</title\s*>", Options, RegexTimeout);
    private static readonly Regex HiddenElement = new(@"<(script|style|noscript|svg|template)\b[^>]*>.*?</\1\s*>", Options, RegexTimeout);
    private static readonly Regex UnclosedHidden = new(@"<(script|style|noscript|svg|template)\b.*\z", Options, RegexTimeout);
    private static readonly Regex BlockTag = new(@"</?(p|div|br|li|h[1-6]|tr|td|th|section|article|header|footer|table)\b[^>]*>", Options, RegexTimeout);
    private static readonly Regex AnyTag = new(@"<[^>]+>", Options, RegexTimeout);
    private static readonly Regex Whitespace = new(@"\s+", Options, RegexTimeout);
    private static readonly Regex SpacesAroundNewline = new(@" *\n *", Options, RegexTimeout);
    private static readonly Regex ManyNewlines = new(@"\n{3,}", Options, RegexTimeout);
    private static readonly Regex MetaTag = new(@"<meta\b[^>]*>", Options, RegexTimeout);
    private static readonly Regex ImgTag = new(@"<img\b[^>]*>", Options, RegexTimeout);
    private static readonly Regex Attribute = new(@"([\w:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", Options, RegexTimeout);

    private readonly TimeSpan _budget = budget ?? TimeSpan.FromSeconds(10);
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve =
        resolve ?? ((host, token) => Dns.GetHostAddressesAsync(host, token));

    public Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken) =>
        RunAsync(url, cancellationToken, token => FetchAsync(url, token));

    public Task<PublicImageFile> ReadImageAsync(Uri url, CancellationToken cancellationToken) =>
        RunAsync(url, cancellationToken, async token =>
        {
            var (final, _, _, bytes, truncated) = await GetAsync(url, ImageAccept, MaxImageBytes,
                type => type is null or "application/octet-stream" || type.StartsWith("image/", StringComparison.OrdinalIgnoreCase), token);
            return truncated ? throw new PublicPageException("too_large") : new PublicImageFile(final, bytes);
        });

    private async Task<T> RunAsync<T>(Uri url, CancellationToken cancellationToken, Func<CancellationToken, Task<T>> read)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_budget);
        try
        {
            var result = await read(budget.Token);
            logger.LogInformation("Public page read {Host}: {Outcome}", url.Host, "ok");
            return result;
        }
        catch (PublicPageException exception)
        {
            logger.LogInformation("Public page read {Host}: {Outcome}", url.Host, exception.Code);
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Public page read {Host}: {Outcome}", url.Host, "timeout");
            throw new PublicPageException("timeout");
        }
        catch (Exception exception) when (exception is HttpRequestException or SocketException or IOException)
        {
            logger.LogInformation("Public page read {Host}: {Outcome}", url.Host, "fetch_failed");
            throw new PublicPageException("fetch_failed");
        }
    }

    private async Task<PublicPageResult> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        var (current, mediaType, charset, bytes, bodyTruncated) = await GetAsync(url, TextAccept, MaxBodyBytes,
            type => type is not null && TextTypes.Contains(type, StringComparer.OrdinalIgnoreCase), cancellationToken);
        var encoding = charset?.ToLowerInvariant() is "iso-8859-1" or "latin1" ? Encoding.Latin1 : Encoding.UTF8;
        var raw = encoding.GetString(bytes);
        var isHtml = mediaType is "text/html" or "application/xhtml+xml";
        var (title, text) = isHtml ? HtmlToText(raw) : (null, Normalize(raw));
        var truncated = bodyTruncated || text.Length > MaxTextChars;
        if (truncated) text = (text.Length > MaxTextChars ? text[..MaxTextChars] : text) + TruncatedMarker;
        return new PublicPageResult(current, title, text, truncated, isHtml ? HtmlImages(raw, current) : []);
    }

    // Every redirect hop is checked before it is requested; the type check runs before the body is read.
    private async Task<(Uri Url, string? MediaType, string? CharSet, byte[] Bytes, bool Truncated)> GetAsync(
        Uri url, string accept, int maxBytes, Func<string?, bool> allowedType, CancellationToken cancellationToken)
    {
        var current = url;
        for (var redirects = 0; ; redirects++)
        {
            await EnsureDestinationAsync(current, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.AcceptLanguage.ParseAdd("pt-BR,pt;q=0.9,en;q=0.8");
            request.Headers.Accept.ParseAdd(accept);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                if (redirects == MaxRedirects) throw new PublicPageException("too_many_redirects");
                current = new Uri(current, location);
                continue;
            }
            if (!response.IsSuccessStatusCode) throw new PublicPageException("fetch_failed");
            var type = response.Content.Headers.ContentType;
            if (!allowedType(type?.MediaType)) throw new PublicPageException("unsupported_content_type");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var (bytes, truncated) = await ReadCappedAsync(stream, maxBytes, cancellationToken);
            return (current, type?.MediaType, type?.CharSet, bytes, truncated);
        }
    }

    private async Task EnsureDestinationAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (!ResearchFaviconNetwork.IsAllowedDestination(uri)) throw new PublicPageException("blocked_destination");
        IPAddress[] addresses;
        try
        {
            addresses = await _resolve(uri.IdnHost.TrimEnd('.'), cancellationToken);
        }
        catch (SocketException)
        {
            throw new PublicPageException("fetch_failed");
        }
        if (!ResearchFaviconNetwork.ArePublicAddresses(addresses)) throw new PublicPageException("blocked_destination");
    }

    private static async Task<(byte[] Bytes, bool Truncated)> ReadCappedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0) return (buffer.ToArray(), false);
            var room = maxBytes - buffer.Length;
            if (read > room)
            {
                buffer.Write(chunk, 0, (int)room);
                return (buffer.ToArray(), true);
            }
            buffer.Write(chunk, 0, read);
        }
    }

    internal static (string? Title, string Text) HtmlToText(string html)
    {
        var titleMatch = TitleElement.Match(html);
        var title = titleMatch.Success ? Normalize(WebUtility.HtmlDecode(titleMatch.Groups[1].Value)) : null;
        var body = HiddenElement.Replace(html, " ");
        body = UnclosedHidden.Replace(body, " ");
        body = TitleElement.Replace(body, " ");
        body = Whitespace.Replace(body, " ");
        body = BlockTag.Replace(body, "\n");
        body = AnyTag.Replace(body, "");
        body = WebUtility.HtmlDecode(body);
        return (string.IsNullOrEmpty(title) ? null : title, Normalize(body));
    }

    // The page's main image (og:image) first, then the content images; relative addresses resolve against the final page URL.
    internal static IReadOnlyList<PublicPageImage> HtmlImages(string html, Uri pageUrl)
    {
        var images = new List<PublicPageImage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? src, string alt)
        {
            if (images.Count >= MaxImages || string.IsNullOrWhiteSpace(src) || !Uri.TryCreate(pageUrl, WebUtility.HtmlDecode(src.Trim()), out var uri) ||
                uri.Scheme is not ("http" or "https") || !seen.Add(uri.AbsoluteUri)) return;
            var text = Normalize(WebUtility.HtmlDecode(alt));
            images.Add(new PublicPageImage(uri.AbsoluteUri, text.Length > MaxAltChars ? text[..MaxAltChars] : text));
        }
        foreach (Match tag in MetaTag.Matches(html))
        {
            var attributes = Attributes(tag.Value);
            if (attributes.GetValueOrDefault("property") == "og:image") Add(attributes.GetValueOrDefault("content"), "");
        }
        foreach (Match tag in ImgTag.Matches(html))
        {
            var attributes = Attributes(tag.Value);
            Add(attributes.GetValueOrDefault("src"), attributes.GetValueOrDefault("alt") ?? "");
        }
        return images;
    }

    private static Dictionary<string, string> Attributes(string tag)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in Attribute.Matches(tag))
            values.TryAdd(attribute.Groups[1].Value, attribute.Groups[2].Success ? attribute.Groups[2].Value : attribute.Groups[3].Value);
        return values;
    }

    private static string Normalize(string text)
    {
        text = Whitespace.Replace(text, m => m.Value.Contains('\n') ? m.Value : " ");
        text = SpacesAroundNewline.Replace(text, "\n");
        text = ManyNewlines.Replace(text, "\n\n");
        return text.Trim();
    }
}
