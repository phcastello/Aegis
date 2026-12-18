// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using Aegis.Application.Google;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Email;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class GmailSentinelSourceTests
{
    [Fact]
    public async Task BaselineAndGooglePagesResumeWithoutReadingHistoricalMail()
    {
        var historyCalls = 0;
        var detailCalls = 0;
        using var client = NewClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/profile"))
                return Profile(historyCalls == 0 ? "100" : "950");
            if (uri.AbsolutePath.EndsWith("/history"))
            {
                historyCalls++;
                if (historyCalls == 1)
                {
                    Assert.Contains("startHistoryId=100", uri.Query);
                    return Json(new
                    {
                        historyId = "950",
                        nextPageToken = "provider/+page",
                        history = new[]
                        {
                            new
                            {
                                id = "101",
                                messages = new[] { new { id = "aggregate-only" } },
                                messagesAdded = new[] { new { message = new { id = "deadline" } },
                                    new { message = new { id = "deadline" } } },
                                labelsRemoved = new[] { new { message = new { id = "older" }, labelIds = new[] { "UNREAD" } } }
                            }
                        }
                    });
                }
                if (historyCalls == 2)
                {
                    Assert.Contains("startHistoryId=100", uri.Query);
                    Assert.Contains("pageToken=provider%2F%2Bpage", uri.Query, StringComparison.OrdinalIgnoreCase);
                    return Json(new { historyId = "951", history = new[] { Added("102", "receipt") } });
                }
                Assert.Contains("startHistoryId=951", uri.Query);
                Assert.DoesNotContain("pageToken=", uri.Query);
                return Json(new { historyId = "952" });
            }
            detailCalls++;
            var id = uri.Segments[^1];
            Assert.Contains(id, new[] { "deadline", "older", "receipt" });
            Assert.Contains(id == "older" ? "format=metadata" : "format=full", uri.Query);
            return Json(Message(id, id == "deadline" ? "A entrega mudou para amanhã." : "Recebido.", id != "older"));
        });

        var started = await Source(client).ReadAsync(null, null, default);
        Assert.Empty(started.Observations);
        Assert.Equal(0, historyCalls);
        Assert.Equal(0, detailCalls);
        var first = await Source(client).ReadAsync(started.Cursor, null, default);
        Assert.True(first.HasMore);
        var added = first.Observations[0];
        Assert.Contains("mudou para amanhã", added.Text);
        Assert.False(added.IsRead);
        Assert.False(added.IsStateOnly);
        Assert.Equal("https://mail.google.com/mail/#all/course", added.Url);
        var state = first.Observations[1];
        Assert.True(state.IsStateOnly);
        Assert.True(state.IsRead);
        Assert.Equal("", state.Text);
        Assert.Equal(added.ThreadKey, state.ThreadKey);
        var next = await Source(client).ReadAsync(first.Cursor, null, default);
        Assert.False(next.HasMore);
        Assert.Equal("Recebido.", Assert.Single(next.Observations).Text);
        Assert.Empty((await Source(client).ReadAsync(next.Cursor, null, default)).Observations);
        Assert.Equal(3, detailCalls);
    }

    [Fact]
    public async Task ExpiredCursorRebaselinesWithoutAnOldMailBurst()
    {
        var profileWatermark = "10";
        using var client = NewClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/profile")) return Profile(profileWatermark);
            Assert.EndsWith("/history", uri.AbsolutePath);
            if (uri.Query.Contains("startHistoryId=10&", StringComparison.Ordinal))
                return new(HttpStatusCode.NotFound);
            Assert.Contains("startHistoryId=200", uri.Query);
            return Json(new { historyId = "201" });
        });

        var source = Source(client);
        var before = await source.ReadAsync(null, null, default);
        profileWatermark = "200";
        var recovered = await source.ReadAsync(before.Cursor, DateTimeOffset.UtcNow.AddDays(-7), default);
        Assert.True(recovered.Rebaselined);
        Assert.False(recovered.HasMore);
        Assert.Empty(recovered.Observations);
        Assert.Empty((await source.ReadAsync(recovered.Cursor, null, default)).Observations);
    }

    [Fact]
    public async Task LargeSingleRecordContinuesWithoutDroppingDetailReads()
    {
        var details = 0;
        using var client = NewClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/profile")) return Profile("100");
            if (uri.AbsolutePath.EndsWith("/history"))
                return Json(new { historyId = "150", history = new[] { Added("101", Enumerable.Range(1, 26).Select(i => $"m{i}").ToArray()) } });
            details++;
            return Json(Message(uri.Segments[^1], "Prazo amanhã."));
        });

        var source = Source(client);
        var before = (await source.ReadAsync(null, null, default)).Cursor;
        var first = await source.ReadAsync(before, null, default);
        Assert.True(first.HasMore);
        Assert.Equal(24, details);
        var last = await Source(client).ReadAsync(first.Cursor, null, default);
        Assert.False(last.HasMore);
        Assert.Equal(2, last.Observations.Count);
        Assert.Equal(26, first.Observations.Concat(last.Observations).Select(o => o.Id).Distinct().Count());
        Assert.Equal(26, details);
    }

    [Fact]
    public async Task RecheckUsesCurrentThreadAndDistinguishesMissingFromUnavailable()
    {
        var mailbox = "authorized@example.test";
        var threadStatus = HttpStatusCode.OK;
        using var client = NewClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/profile")) return Profile("80", mailbox);
            if (uri.AbsolutePath.EndsWith("/history"))
                return Json(new { historyId = "81", history = new[] { Added("81", "initial") } });
            if (uri.AbsolutePath.EndsWith("/messages/initial"))
                return Json(Message("initial", "Prazo sexta."));
            Assert.EndsWith("/threads/course", uri.AbsolutePath);
            if (threadStatus != HttpStatusCode.OK) return new(threadStatus);
            return Json(new
            {
                id = "course",
                messages = new[]
                {
                    Message("initial", "Prazo sexta."),
                    Message("latest", "Prazo agora às 18h.", false, 1000),
                    Message("own-reply", "Mensagem enviada do próprio usuário.", false, 2000, ["SENT"])
                }
            });
        });
        var source = Source(client);
        var cursor = (await source.ReadAsync(null, null, default)).Cursor;
        var original = Assert.Single((await source.ReadAsync(cursor, null, default)).Observations);
        var refreshed = await source.RecheckAsync(original, default);
        Assert.NotNull(refreshed);
        Assert.Equal(original.ThreadKey, refreshed.ThreadKey);
        Assert.EndsWith(":latest", refreshed.Id);
        Assert.Contains("Prazo agora às 18h.", refreshed.Text);
        Assert.Contains("Prazo sexta.", refreshed.Text);
        Assert.DoesNotContain("Mensagem enviada", refreshed.Text);
        threadStatus = HttpStatusCode.NotFound;
        Assert.Null(await source.RecheckAsync(original, default));
        threadStatus = HttpStatusCode.TooManyRequests;
        var error = await Assert.ThrowsAsync<SentinelSourceException>(() => source.RecheckAsync(original, default));
        Assert.Equal("gmail_unavailable", error.Code);
        Assert.Null(error.Authentication);
        mailbox = "replacement@example.test";
        error = await Assert.ThrowsAsync<SentinelSourceException>(() => source.RecheckAsync(original, default));
        Assert.Equal("gmail_reauthorization_required", error.Code);
        Assert.True((await source.ReadAsync(cursor, null, default)).Rebaselined);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredGmailAccessOffersTheConfiguredConnectEntryPoint(bool configured)
    {
        using var client = NewClient(_ => new(HttpStatusCode.Unauthorized));
        var options = new GmailOptions();
        if (configured)
        {
            options.ClientId = "fixture-client";
            options.ClientSecret = "fixture-secret";
            options.RedirectUri = "https://aegis.example.test/api/email/oauth/callback";
        }
        ISentinelSource source = new GmailService(client, Options.Create(options), new TestTokenProvider());

        var error = await Assert.ThrowsAsync<SentinelSourceException>(() => source.ReadAsync(null, null, default));
        Assert.Equal("gmail_reauthorization_required", error.Code);
        Assert.NotNull(error.Authentication);
        Assert.Equal("Gmail", error.Authentication.SourceName);
        Assert.Equal(configured ? "https://aegis.example.test/api/email/connect?redirect=true" : null,
            error.Authentication.ReconnectUrl?.AbsoluteUri);
    }

    private static ISentinelSource Source(HttpClient client) =>
        new GmailService(client, Options.Create(new GmailOptions()), new TestTokenProvider());

    private static HttpClient NewClient(Func<HttpRequestMessage, HttpResponseMessage> handle) =>
        new(new StubGmailHandler(handle));

    private static HttpResponseMessage Profile(string historyId, string mailbox = "authorized@example.test") =>
        Json(new { emailAddress = mailbox, historyId });

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static object Added(string id, params string[] messages) =>
        new { id, messagesAdded = messages.Select(messageId => new { message = new { id = messageId } }).ToArray() };

    private static object Message(string id, string body, bool unread = true, long offsetMs = 0, string[]? labels = null) =>
        new
        {
            id,
            threadId = "course",
            labelIds = labels ?? (unread ? ["INBOX", "UNREAD"] : ["INBOX"]),
            internalDate = (1795946400000 + offsetMs).ToString(),
            payload = new
            {
                mimeType = "text/plain",
                headers = new[] { new { name = "From", value = "professor@example.test" }, new { name = "Subject", value = "Entrega" } },
                body = new { data = Convert.ToBase64String(Encoding.UTF8.GetBytes(body)).TrimEnd('=').Replace('+', '-').Replace('/', '_') }
            }
        };

    private sealed class TestTokenProvider : IGoogleAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(string requiredScope, CancellationToken cancellationToken = default)
        {
            Assert.Equal(GoogleScopes.Gmail, requiredScope);
            return Task.FromResult("fixture");
        }
    }

    private sealed class StubGmailHandler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("gmail.googleapis.com", request.RequestUri!.Host);
            Assert.Equal("fixture", request.Headers.Authorization!.Parameter);
            return Task.FromResult(handle(request));
        }
    }
}
