// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Email;
using Aegis.Domain;

namespace Aegis.Application.Tests;

// Records Gmail spam marks and reports labels from them; the other Gmail calls are not used by these tests.
internal sealed class SpamRecordingEmailService : IEmailService
{
    public List<string> SpamIds { get; } = [];
    public Exception? FailWith { get; init; }

    public Task<EmailModificationResult> MarkSpamAsync(IReadOnlyList<string> ids, CancellationToken token = default)
    {
        SpamIds.AddRange(ids);
        if (FailWith is not null) throw FailWith;
        return Task.FromResult(new EmailModificationResult(EmailActionTypes.MarkSpam, ids.Count, ids.Count, ids));
    }

    public Task<IReadOnlyList<EmailSummaryData>> ReadEmailMetadataBatchAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EmailSummaryData>>(ids.Select(id => new EmailSummaryData(
            id, "thread-1", null, null, null, null, null,
            SpamIds.Contains(id) ? ["SPAM"] : ["INBOX"], [], false, false, false)).ToList());

    public Task<EmailSearchResultData> SearchEmailsAsync(string? query, int? limit = null, bool? includeRead = null, int? newerThanDays = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<EmailContentData> ReadEmailAsync(string emailId, EmailBodyReadPurpose readPurpose = EmailBodyReadPurpose.Full, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<ThreadData> ReadThreadAsync(string threadId, EmailBodyReadPurpose readPurpose = EmailBodyReadPurpose.Full, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<EmailModificationResult> MarkReadAsync(IReadOnlyList<string> ids, CancellationToken token = default) => throw new NotImplementedException();
    public Task<EmailModificationResult> MarkUnreadAsync(IReadOnlyList<string> ids, CancellationToken token = default) => throw new NotImplementedException();
    public Task<EmailModificationResult> StarAsync(IReadOnlyList<string> ids, CancellationToken token = default) => throw new NotImplementedException();
    public Task<EmailModificationResult> UnstarAsync(IReadOnlyList<string> ids, CancellationToken token = default) => throw new NotImplementedException();
    public Task<EmailModificationResult> MarkImportantAsync(IReadOnlyList<string> ids, CancellationToken token = default) => throw new NotImplementedException();
    public Task<EmailModificationResult> UnmarkImportantAsync(IReadOnlyList<string> ids, CancellationToken token = default) => throw new NotImplementedException();
}
