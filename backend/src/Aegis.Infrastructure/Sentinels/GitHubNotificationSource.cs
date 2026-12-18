// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Application.Sentinels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Sentinels;

public sealed class GitHubOptions
{
    // Classic personal access token from AEGIS_GITHUB_TOKEN. Never logged.
    public string Token { get; set; } = string.Empty;
}

// Read-only: GET /notifications only. Nothing is marked as read and nothing else is written on GitHub.
public sealed class GitHubNotificationSource(HttpClient http, IOptions<GitHubOptions> options, TimeProvider clock,
    ILogger<GitHubNotificationSource>? log = null) : ISentinelSource
{
    public const string SourceKind = "github";
    public const string NotificationsUrl = "https://github.com/notifications";
    internal const int MaximumPages = 3;
    private const string ListPath = "notifications?all=false&participating=false&per_page=50";
    private static readonly TimeSpan RateLimitBackoff = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Kind => SourceKind;

    // Cursor: Pending before the baseline; LastModified goes back as If-Modified-Since; NotBefore honours X-Poll-Interval and rate limits;
    // Mark is the newest updated_at seen, so threads already unread at activation (not newer than it) are never judged.
    internal sealed record Cursor(bool Pending = false, string? LastModified = null, DateTimeOffset? NotBefore = null, DateTimeOffset? Mark = null);
    internal sealed record NotificationThread(string Id, [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
        string Reason, NotificationSubject? Subject, NotificationRepository? Repository);
    internal sealed record NotificationSubject(string? Title, string? Type);
    internal sealed record NotificationRepository([property: JsonPropertyName("full_name")] string? FullName);

    private bool Configured => !string.IsNullOrWhiteSpace(options.Value.Token);

    // Activation (no cursor) only checks the token and stores the baseline; the first poll sets it without notices.
    public async Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct)
    {
        if (cursor is not null) return await PollAsync(Parse(cursor), ct);
        if (!Configured) throw new SentinelSourceException("github_not_configured");
        return new(Save(new(Pending: true)), []);
    }

    public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
        Task.FromResult<SentinelObservation?>(null);

    private async Task<SentinelSourceBatch> PollAsync(Cursor state, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!Configured) return Silent(state, "github_not_configured");
        if (state.NotBefore is { } wait && wait > now) return Silent(state, "no_changes");

        var threads = new List<NotificationThread>();
        string? lastModified = null;
        DateTimeOffset? notBefore = null;
        Uri? page = new(ListPath, UriKind.Relative);
        string? round = null;
        for (var number = 1; page is not null; number++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, page);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.Token);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            if (number == 1 && !state.Pending && state.LastModified is { } since)
                request.Headers.TryAddWithoutValidation("If-Modified-Since", since);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, ct); }
            catch (HttpRequestException error)
            {
                log?.LogWarning("GitHub notifications request failed: {Error}.", error.GetType().Name);
                return Silent(state, "source_unavailable");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Silent(state, "source_unavailable");
            }

            using (response)
            {
                var status = (int)response.StatusCode;
                if (status == 304) return Silent(state with { Pending = false, NotBefore = PollAt(response, now) }, "no_changes");
                if (status == 401 || status == 403 && !IsRateLimited(response)) return Silent(state, "github_unauthorized");
                if (status is 403 or 429) return Silent(state with { Pending = false, NotBefore = RetryAt(response, now) }, "rate_limited");
                if (status != 200)
                {
                    log?.LogWarning("GitHub notifications answered {Status}.", status);
                    return Silent(state, "source_unavailable");
                }
                try
                {
                    var items = await JsonSerializer.DeserializeAsync<NotificationThread[]>(
                        await response.Content.ReadAsStreamAsync(ct), Json, ct);
                    threads.AddRange(items ?? []);
                }
                catch (JsonException)
                {
                    return Silent(state, "source_unavailable");
                }
                lastModified ??= Header(response, "Last-Modified");
                notBefore ??= PollAt(response, now);
                page = NextPage(response);
                if (page is not null && number == MaximumPages)
                {
                    // Pages after this one are not read; the cursor keeps this page's Last-Modified, so they return only when the list changes.
                    round = "too_many_notifications";
                    break;
                }
            }
        }

        var mark = threads.Select(thread => (DateTimeOffset?)thread.UpdatedAt).Append(state.Mark).Max();
        var cursor = new Cursor(false, lastModified ?? state.LastModified, notBefore, mark);
        if (state.Pending) return new(Save(cursor), [], Rebaselined: true);
        var fresh = threads.Where(thread => state.Mark is not { } baseline || thread.UpdatedAt > baseline);
        var observations = fresh.Select(thread => new SentinelObservation(
            $"{thread.Id}:{thread.UpdatedAt.ToUniversalTime():O}", thread.Id, thread.UpdatedAt,
            thread.Subject?.Title ?? "", "", Describe(thread), IsRead: false, Url: NotificationsUrl)).ToArray();
        return new(Save(cursor), observations, Round: round ?? (observations.Length == 0 ? "no_changes" : null));
    }

    private static string Describe(NotificationThread thread) =>
        $"Tipo: {thread.Subject?.Type ?? "desconhecido"}. Motivo: {thread.Reason}. Repositório: {thread.Repository?.FullName ?? "desconhecido"}.";

    private static SentinelSourceBatch Silent(Cursor state, string reason) => new(Save(state), [], Round: reason);

    private static string Save(Cursor cursor) => JsonSerializer.Serialize(cursor, Json);

    // A damaged cursor starts a new baseline, which never notifies: the safe side of a corrupted checkpoint.
    private static Cursor Parse(string cursor)
    {
        try { return JsonSerializer.Deserialize<Cursor>(cursor, Json) ?? new(Pending: true); }
        catch (JsonException) { return new(Pending: true); }
    }

    private DateTimeOffset? PollAt(HttpResponseMessage response, DateTimeOffset now) =>
        int.TryParse(Header(response, "X-Poll-Interval"), out var seconds) && seconds > 0 ? now.AddSeconds(seconds) : null;

    // GitHub also answers 403 for a token without the needed scope; only these headers mark a rate limit.
    private static bool IsRateLimited(HttpResponseMessage response) =>
        Header(response, "Retry-After") is not null || Header(response, "X-RateLimit-Remaining") == "0";

    private DateTimeOffset RetryAt(HttpResponseMessage response, DateTimeOffset now)
    {
        if (int.TryParse(Header(response, "Retry-After"), out var seconds) && seconds > 0) return now.AddSeconds(seconds);
        if (Header(response, "X-RateLimit-Remaining") == "0" &&
            long.TryParse(Header(response, "X-RateLimit-Reset"), out var reset))
            return DateTimeOffset.FromUnixTimeSeconds(reset);
        return now + RateLimitBackoff;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? values.FirstOrDefault() : null;

    // Follows rel="next" only to api.github.com, so the token never goes to another host.
    private static Uri? NextPage(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var links)) return null;
        foreach (var link in links.SelectMany(value => value.Split(',')))
        {
            var parts = link.Split(';');
            if (parts.Length < 2 || !parts.Skip(1).Any(part => part.Trim() == "rel=\"next\"")) continue;
            return Uri.TryCreate(parts[0].Trim().Trim('<', '>'), UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.Host == "api.github.com" ? uri : null;
        }
        return null;
    }
}
