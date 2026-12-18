// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net;
using System.Text;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class GitHubNotificationSentinelTests
{
    private const string Objective = "Avisos importantes do GitHub";
    private const string LastModifiedValue = "Thu, 17 Dec 2026 11:59:00 GMT";
    private static readonly (string Name, string Value) LastModified = ("Last-Modified", LastModifiedValue);
    private const string Silent = """{"outcome":"silent","reason":"not_relevant","factKey":null,"materialKey":null,"completion":"unknown","summary":null,"quote":null,"recheckAt":null,"expiresAt":null}""";

    private static string Notify(string material) =>
        $$"""{"outcome":"notify","reason":"material_change","factKey":"github-revisao","materialKey":"{{material}}","completion":"unknown","summary":"Pedido de revisão seu no repositório de teste.","quote":"Review requested","recheckAt":null,"expiresAt":null}""";

    // Source level: the HTTP exchange is scripted and every request is recorded.
    [Fact]
    public async Task BaselineStoresACursorWithoutNetworkAndTheFirstPollNeverNotifies()
    {
        var http = new FakeGitHub();
        var source = Source(http);
        var activation = await source.ReadAsync(null, null, default);
        Assert.Empty(http.Sent);
        Assert.Empty(activation.Observations);

        http.Reply(HttpStatusCode.OK, Threads(Thread("1", "2026-12-16T10:00:00Z")), LastModified);
        var first = await source.ReadAsync(activation.Cursor, null, default);
        Assert.True(first.Rebaselined);
        Assert.Empty(first.Observations);
        Assert.Null(http.Sent.Single().IfModifiedSince);
    }

    [Fact]
    public async Task MissingTokenIsAnActivationErrorAndASilentRoundOnPoll()
    {
        var http = new FakeGitHub();
        var source = Source(http, token: "");
        var error = await Assert.ThrowsAsync<SentinelSourceException>(() => source.ReadAsync(null, null, default));
        Assert.Equal("github_not_configured", error.Code);
        var round = await source.ReadAsync("""{"pending":false}""", null, default);
        Assert.Equal("github_not_configured", round.Round);
        Assert.Empty(http.Sent);
    }

    [Fact]
    public async Task NotModifiedSendsIfModifiedSinceAndMakesNoObservations()
    {
        var http = new FakeGitHub();
        var source = Source(http);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;
        http.Reply(HttpStatusCode.OK, Threads(), LastModified);
        cursor = (await source.ReadAsync(cursor, null, default)).Cursor;

        http.Reply(HttpStatusCode.NotModified);
        var batch = await source.ReadAsync(cursor, null, default);
        Assert.Equal("no_changes", batch.Round);
        Assert.Empty(batch.Observations);
        Assert.Equal(LastModifiedValue, http.Sent.Last().IfModifiedSince);
        Assert.Equal(LastModifiedValue, JsonLastModified(batch.Cursor));
    }

    [Fact]
    public async Task UnauthorizedKeepsTheCursorAndRateLimitWaitsForRetryAfter()
    {
        var clock = new TestClock();
        var http = new FakeGitHub();
        var source = Source(http, clock: clock);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;

        http.Reply(HttpStatusCode.Unauthorized);
        var unauthorized = await source.ReadAsync(cursor, null, default);
        Assert.Equal("github_unauthorized", unauthorized.Round);
        Assert.Equal(cursor, unauthorized.Cursor);

        http.Reply((HttpStatusCode)429, null, ("Retry-After", "300"));
        var limited = await source.ReadAsync(cursor, null, default);
        Assert.Equal("rate_limited", limited.Round);
        var sent = http.Sent.Count;

        // Retry-After is respected: no request before the stored instant.
        var early = await source.ReadAsync(limited.Cursor, null, default);
        Assert.Equal("no_changes", early.Round);
        Assert.Equal(sent, http.Sent.Count);

        clock.Advance(TimeSpan.FromSeconds(301));
        http.Reply(HttpStatusCode.NotModified);
        Assert.Equal("no_changes", (await source.ReadAsync(limited.Cursor, null, default)).Round);
        Assert.Equal(sent + 1, http.Sent.Count);
    }

    [Fact]
    public async Task ForbiddenIsRateLimitedOnlyWithRateLimitHeaders()
    {
        var http = new FakeGitHub();
        var source = Source(http);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;

        http.Reply(HttpStatusCode.Forbidden);
        Assert.Equal("github_unauthorized", (await source.ReadAsync(cursor, null, default)).Round);

        http.Reply(HttpStatusCode.Forbidden, null, ("X-RateLimit-Remaining", "0"));
        Assert.Equal("rate_limited", (await source.ReadAsync(cursor, null, default)).Round);
    }

    [Fact]
    public async Task XPollIntervalDelaysTheNextRequest()
    {
        var clock = new TestClock();
        var http = new FakeGitHub();
        var source = Source(http, clock: clock);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;
        http.Reply(HttpStatusCode.OK, Threads(), LastModified, ("X-Poll-Interval", "60"));
        cursor = (await source.ReadAsync(cursor, null, default)).Cursor;
        var sent = http.Sent.Count;

        Assert.Equal("no_changes", (await source.ReadAsync(cursor, null, default)).Round);
        Assert.Equal(sent, http.Sent.Count);
    }

    [Fact]
    public async Task ThreadsBecomeObservationsIdentifiedByIdAndUpdatedAtAndOnlyGetRequests()
    {
        var http = new FakeGitHub();
        var source = Source(http);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;
        http.Reply(HttpStatusCode.OK, Threads(), LastModified);
        cursor = (await source.ReadAsync(cursor, null, default)).Cursor;
        http.Reply(HttpStatusCode.OK, Threads(Thread("7", "2026-12-17T11:00:00Z"), Thread("8", "2026-12-17T11:30:00Z")), LastModified);
        var batch = await source.ReadAsync(cursor, null, default);
        Assert.Equal(new[] { "7:2026-12-17T11:00:00.0000000+00:00", "8:2026-12-17T11:30:00.0000000+00:00" },
            batch.Observations.Select(o => o.Id).ToArray());
        Assert.Equal(new[] { "7", "8" }, batch.Observations.Select(o => o.ThreadKey).ToArray());
        Assert.Contains("Motivo: review_requested", batch.Observations[0].Text);
        Assert.Contains("owner/repo", batch.Observations[0].Text);
        Assert.Null(batch.Round);
        Assert.All(http.Sent, sent => Assert.Equal("GET", sent.Method));
        Assert.All(http.Sent, sent => Assert.DoesNotContain("threads", sent.Path));
    }

    // Worker level: real evaluator with a fake model, in-memory database and a fake clock.
    [Fact]
    public async Task NewThreadIsJudgedByTheModelAndNotifiedOnce()
    {
        await using var f = new Fixture();
        await f.ActivateAsync();
        await f.RunAsync(Threads(Thread("1", "2026-12-16T10:00:00Z")), LastModified);
        Assert.Equal(0, f.Model.Calls);

        f.Model.Answers.Enqueue(Notify("revisao-pedida"));
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(Threads(Thread("2", "2026-12-17T11:00:00Z")), LastModified);
        Assert.Equal(1, f.Model.Calls);
        Assert.Contains("notificação do GitHub", f.Model.Policies.Single());
        Assert.Equal(1, await f.Db.Set<ProactiveNotification>().CountAsync());
    }

    // Real GitHub returns the whole unread list on every 200, so the unread thread from the baseline comes back too.
    [Fact]
    public async Task ThreadUnreadAtActivationIsNotJudgedWhenTheListReturnsWithANewThread()
    {
        await using var f = new Fixture();
        await f.ActivateAsync();
        await f.RunAsync(Threads(Thread("1", "2026-12-16T10:00:00Z"), Thread("3", "2026-12-15T09:00:00Z")), LastModified);

        f.Model.Answers.Enqueue(Notify("revisao-pedida"));
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(Threads(Thread("2", "2026-12-17T11:00:00Z"), Thread("1", "2026-12-16T10:00:00Z"),
            Thread("3", "2026-12-15T09:00:00Z")), LastModified);

        Assert.Equal(1, f.Model.Calls);
        Assert.Equal(1, await f.Db.Set<ProactiveNotification>().CountAsync());
    }

    [Fact]
    public async Task SameUpdateTwiceIsEvaluatedAndNotifiedOnce()
    {
        await using var f = new Fixture();
        await f.ActivateAsync();
        await f.RunAsync(Threads(), LastModified);

        f.Model.Answers.Enqueue(Notify("revisao-pedida"));
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(Threads(Thread("2", "2026-12-17T11:00:00Z")), LastModified);
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(Threads(Thread("2", "2026-12-17T11:00:00Z")), LastModified);

        Assert.Equal(1, f.Model.Calls);
        Assert.Equal(1, await f.Db.Set<ProactiveNotification>().CountAsync());
    }

    [Fact]
    public async Task AdvancedUpdatedAtIsEvaluatedAgain()
    {
        await using var f = new Fixture();
        await f.ActivateAsync();
        await f.RunAsync(Threads(), LastModified);

        f.Model.Answers.Enqueue(Notify("revisao-pedida"));
        f.Model.Answers.Enqueue(Notify("revisao-refeita"));
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(Threads(Thread("2", "2026-12-17T11:00:00Z")), LastModified);
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(Threads(Thread("2", "2026-12-17T11:45:00Z")), LastModified);

        Assert.Equal(2, f.Model.Calls);
        Assert.Equal(2, await f.Db.Set<ProactiveNotification>().CountAsync());
    }

    [Fact]
    public async Task NotModifiedNeverCallsTheModel()
    {
        await using var f = new Fixture();
        await f.ActivateAsync();
        await f.RunAsync(Threads(), LastModified);

        f.Clock.Advance(TimeSpan.FromMinutes(6));
        await f.RunAsync(null);
        Assert.Equal(0, f.Model.Calls);
        Assert.Equal(0, await f.Db.Set<ProactiveNotification>().CountAsync());
    }

    [Fact]
    public async Task MissingTokenStopsActivationWithItsReason()
    {
        await using var f = new Fixture(token: "");
        var conversation = new Conversation("GitHub");
        f.Db.Conversations.Add(conversation);
        await f.Db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<SentinelException>(() =>
            f.Service.CreateAsync(conversation.Id, Objective, ["github"], null, default));
        Assert.Equal("github_not_configured", error.Code);
        Assert.Contains("token clássico", error.Message);
    }

    [Fact]
    public async Task IntervalDefaultsToFiveMinutesAndCanBeChangedInChat()
    {
        await using var f = new Fixture();
        await f.ActivateAsync();
        var sentinel = await f.Db.Sentinels.SingleAsync();
        Assert.Equal(5, sentinel.IntervalMinutes);
        var updated = await f.Service.UpdateAsync(sentinel.Id, null, null, 10, null, default);
        Assert.Equal(10, updated.IntervalMinutes);
    }

    [Fact]
    public async Task TheTokenNeverAppearsInLogs()
    {
        const string secret = "ghp_SECRET_TOKEN_VALUE";
        var logs = new CaptureLogger();
        var http = new FakeGitHub();
        var source = Source(http, secret, logger: logs);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;
        http.Reply(HttpStatusCode.InternalServerError, "boom " + secret);
        Assert.Equal("source_unavailable", (await source.ReadAsync(cursor, null, default)).Round);
        http.Throw(new HttpRequestException("failed with " + secret));
        Assert.Equal("source_unavailable", (await source.ReadAsync(cursor, null, default)).Round);
        http.Reply(HttpStatusCode.Unauthorized);
        await source.ReadAsync(cursor, null, default);
        Assert.NotEmpty(logs.Lines);
        Assert.DoesNotContain(logs.Lines, line => line.Contains(secret));
    }

    private sealed class CaptureLogger : ILogger<GitHubNotificationSource>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }

    private static GitHubNotificationSource Source(FakeGitHub http, string token = "test-token", TimeProvider? clock = null,
        ILogger<GitHubNotificationSource>? logger = null) =>
        new(new HttpClient(http) { BaseAddress = new Uri("https://api.github.com/") },
            Options.Create(new GitHubOptions { Token = token }), clock ?? new TestClock(), logger);

    private static string Thread(string id, string updatedAt, string title = "Review requested on PR") =>
        "{\"id\":\"" + id + "\",\"updated_at\":\"" + updatedAt + "\",\"reason\":\"review_requested\",\"subject\":{\"title\":\"" +
        title + "\",\"type\":\"PullRequest\"},\"repository\":{\"full_name\":\"owner/repo\"}}";

    private static string Threads(params string[] items) => "[" + string.Join(',', items) + "]";

    private static string JsonLastModified(string cursor) =>
        System.Text.Json.JsonDocument.Parse(cursor).RootElement.GetProperty("lastModified").GetString()!;

    private sealed record Sent(string Method, string? IfModifiedSince, string Path = "");

    // Scripted GitHub: one queued reply per request; requests are recorded as method and conditional header only.
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> replies = new();
        public List<Sent> Sent { get; } = [];
        private Exception? failure;
        public void Throw(Exception error) => failure = error;

        public void Reply(HttpStatusCode status, string? body = null, params (string Name, string Value)[] headers)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body ?? "[]", Encoding.UTF8, "application/json"),
            };
            // Real responses carry Last-Modified as a content header; the source looks in both places.
            foreach (var (name, value) in headers) response.Content.Headers.TryAddWithoutValidation(name, value);
            replies.Enqueue(response);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add(new(request.Method.Method, request.Headers.TryGetValues("If-Modified-Since", out var values)
                ? values.Single() : null, request.RequestUri!.PathAndQuery));
            if (failure is { } error) { failure = null; throw error; }
            return Task.FromResult(replies.Dequeue());
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public TestClock Clock { get; } = new();
        public FakeGitHub GitHub { get; } = new();
        public FakeModel Model { get; } = new();
        public SentinelService Service { get; }
        public SentinelProcessor Processor { get; }

        public Fixture(string token = "test-token")
        {
            var transactions = new ReminderInterventionStore(Db, Clock);
            ISentinelSource[] sources = [Source(GitHub, token, Clock)];
            Service = new(Db, transactions, sources, Clock);
            Processor = new(Db, transactions, sources, new SentinelEvaluator(Model), Clock);
        }

        public async Task ActivateAsync()
        {
            var conversation = new Conversation("GitHub");
            Db.Conversations.Add(conversation);
            await Db.SaveChangesAsync();
            await Service.CreateAsync(conversation.Id, Objective, ["github"], null, default);
        }

        // One poll: the scripted reply, then one processing turn. No list answers 304.
        public async Task RunAsync(string? list, params (string Name, string Value)[] headers)
        {
            if (list is null) GitHub.Reply(HttpStatusCode.NotModified);
            else GitHub.Reply(HttpStatusCode.OK, list, headers);
            await Processor.ProcessNextAsync(default);
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class FakeModel : IAegisModelClient
    {
        public Queue<string> Answers { get; } = new();
        public List<string> Policies { get; } = [];
        public int Calls => Policies.Count;

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Policies.Add(request.Request.InputItems![0].GetProperty("content").GetString()!);
            var content = Answers.Count > 0 ? Answers.Dequeue() : Silent;
            return Task.FromResult(new ModelToolResponse(content, "fake", "fake", ModelPurpose.Chat, [], [], null, null,
                new LlmRequestAuditData("fake", "sentinel", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
