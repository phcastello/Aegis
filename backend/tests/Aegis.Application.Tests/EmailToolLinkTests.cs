// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Email;
using Aegis.Application.Email.Tools;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Xunit;

namespace Aegis.Application.Tests;

// Fake Gmail: returns fixed messages, so the links come only from the thread ids.
public sealed class EmailToolLinkTests
{
    private const string ThreadId = "19ab123456789abc";

    [Fact]
    public async Task Search_gives_each_message_its_gmail_thread_link_and_none_without_thread()
    {
        var service = new FakeEmailService(
            search: new EmailSearchResultData(
            [
                Summary("m1", ThreadId),
                Summary("m2", "")
            ], 2));
        var result = await new EmailSearchTool(service, new NoopContextService())
            .ExecuteAsync(Json("{}"), Context());

        Assert.True(result.Success);
        var emails = JsonDocument.Parse(result.Content).RootElement.GetProperty("emails");
        Assert.Equal($"https://mail.google.com/mail/#all/{ThreadId}", emails[0].GetProperty("link").GetString());
        Assert.False(emails[1].TryGetProperty("link", out _) && emails[1].GetProperty("link").ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Read_gives_the_thread_link_of_the_opened_message()
    {
        var service = new FakeEmailService(read: new EmailContentData(
            "m1", ThreadId, "loja@example.test", "owner@example.test", null, "Ingresso", null,
            "Corpo", null, [], [], false, false, false));
        var result = await new EmailReadTool(service, new NoopContextService())
            .ExecuteAsync(Json("""{"emailId":"m1"}"""), Context());

        Assert.True(result.Success);
        var email = JsonDocument.Parse(result.Content).RootElement.GetProperty("email");
        Assert.Equal($"https://mail.google.com/mail/#all/{ThreadId}", email.GetProperty("link").GetString());
    }

    [Fact]
    public void Speech_drops_a_trailing_markdown_link_and_keeps_the_sentence()
    {
        var spoken = new SpeechTextFilter().Append(
            $"Achei o ingresso do evento. [Abrir no Gmail](https://mail.google.com/mail/#all/{ThreadId})");

        Assert.Equal("Achei o ingresso do evento.", spoken.Trim());
    }

    [Fact]
    public void Speech_keeps_a_content_label_mid_sentence_without_its_url()
    {
        var spoken = new SpeechTextFilter().Append("A [Feira de Exemplo](https://example.test/feira) começa às 10h.");

        Assert.Equal("A Feira de Exemplo começa às 10h.", spoken.Trim());
    }

    private static EmailSummaryData Summary(string id, string threadId) => new(
        id, threadId, "loja@example.test", null, "Ingresso", null, null, [], [], false, false, false);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static ToolExecutionContext Context() => new(Guid.NewGuid(), Guid.NewGuid(), "acha meu ingresso");

    private sealed class FakeEmailService(EmailSearchResultData? search = null, EmailContentData? read = null) : IEmailService
    {
        public Task<EmailSearchResultData> SearchEmailsAsync(string? query, int? limit = null, bool? includeRead = null,
            int? newerThanDays = null, CancellationToken cancellationToken = default) => Task.FromResult(search!);

        public Task<EmailContentData> ReadEmailAsync(string emailId, EmailBodyReadPurpose readPurpose = EmailBodyReadPurpose.Full,
            CancellationToken cancellationToken = default) => Task.FromResult(read!);

        public Task<IReadOnlyList<EmailSummaryData>> ReadEmailMetadataBatchAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ThreadData> ReadThreadAsync(string threadId, EmailBodyReadPurpose readPurpose = EmailBodyReadPurpose.Full, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkReadAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkUnreadAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> StarAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> UnstarAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkImportantAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkSpamAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> UnmarkImportantAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class NoopContextService : IEmailToolContextService
    {
        public Task RememberSearchAsync(Guid conversationId, IReadOnlyList<EmailSummaryData> emails, string sourceToolName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RememberEmailAsync(Guid conversationId, EmailContentData email, string sourceToolName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RememberModifiedEmailsAsync(Guid conversationId, IReadOnlyList<EmailSummaryData> emails, string sourceToolName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RememberThreadAsync(Guid conversationId, ThreadData thread, string sourceToolName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<EmailContextResolution> ResolveAsync(Guid conversationId, IReadOnlyList<string> emailIds, string? selectionKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasRecentEmailContextAsync(Guid conversationId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task RememberModifiedAttemptAsync(Guid conversationId, IReadOnlyList<string> emailIds, string humanSummary, string sourceToolName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
