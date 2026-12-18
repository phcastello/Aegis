// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Infrastructure.Sentinels;

public interface IWeatherAlertFeed
{
    Task<string> ReadAsync(CancellationToken ct);
}

// The INMET endpoint resets clients that do not look like a browser.
public sealed class WeatherAlertFeedReader(HttpClient http) : IWeatherAlertFeed
{
    public const string Endpoint = "https://apiprevmet3.inmet.gov.br/avisos/ativos";
    private const string BrowserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

    public async Task<string> ReadAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.UserAgent.ParseAdd(BrowserAgent);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(timeout.Token);
    }
}
