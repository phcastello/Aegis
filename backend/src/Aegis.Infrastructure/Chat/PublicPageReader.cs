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

/// <summary>Fetches one public page for read_public_page. Every hop is checked before the request; the handler pins the dialed address.</summary>
public sealed class PublicPageReader(
    HttpClient http,
    ILogger<PublicPageReader> logger,
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) : IPublicPageReader
{
    private const int MaxRedirects = 3;
    private const int MaxBodyBytes = 2 * 1024 * 1024;
    // shortcut: fixed text cap; the model gets at most this many characters per read.
    private const int MaxTextChars = 20000;
    private const string TruncatedMarker = " [texto truncado]";
    private const string UserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    private static readonly string[] TextTypes = ["text/html", "application/xhtml+xml", "text/plain", "application/json", "application/xml", "text/xml"];
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);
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

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve =
        resolve ?? ((host, token) => Dns.GetHostAddressesAsync(host, token));

    public async Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        try
        {
            var result = await FetchAsync(url, budget.Token);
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
        var current = url;
        for (var redirects = 0; ; redirects++)
        {
            await EnsureDestinationAsync(current, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.AcceptLanguage.ParseAdd("pt-BR,pt;q=0.9,en;q=0.8");
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,text/plain;q=0.8,application/json;q=0.7");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                if (redirects == MaxRedirects) throw new PublicPageException("too_many_redirects");
                current = new Uri(current, location);
                continue;
            }
            if (!response.IsSuccessStatusCode) throw new PublicPageException("fetch_failed");

            var type = response.Content.Headers.ContentType;
            if (type?.MediaType is not { } mediaType || !TextTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
                throw new PublicPageException("unsupported_content_type");
            var encoding = type.CharSet?.ToLowerInvariant() is "iso-8859-1" or "latin1" ? Encoding.Latin1 : Encoding.UTF8;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var (bytes, bodyTruncated) = await ReadCappedAsync(stream, cancellationToken);
            var raw = encoding.GetString(bytes);
            var (title, text) = mediaType is "text/html" or "application/xhtml+xml" ? HtmlToText(raw) : (null, Normalize(raw));
            var truncated = bodyTruncated || text.Length > MaxTextChars;
            if (truncated) text = (text.Length > MaxTextChars ? text[..MaxTextChars] : text) + TruncatedMarker;
            return new PublicPageResult(current, title, text, truncated);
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

    private static async Task<(byte[] Bytes, bool Truncated)> ReadCappedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0) return (buffer.ToArray(), false);
            var room = MaxBodyBytes - buffer.Length;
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

    private static string Normalize(string text)
    {
        text = Whitespace.Replace(text, m => m.Value.Contains('\n') ? m.Value : " ");
        text = SpacesAroundNewline.Replace(text, "\n");
        text = ManyNewlines.Replace(text, "\n\n");
        return text.Trim();
    }
}
