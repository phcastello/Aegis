// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Email;
using Aegis.Application.Google;
using Aegis.Application.Sentinels;

namespace Aegis.Infrastructure.Email;

public sealed partial class GmailService : ISentinelSource
{
    private const string SentinelGmailRoot = "https://gmail.googleapis.com/gmail/v1/users/me";
    private const int SentinelHistoryPageSize = 25;
    private const int SentinelDetailsPerRun = 24;
    private const int SentinelBodyLimit = 4096;
    private const int SentinelThreadContextMessages = 4;

    string ISentinelSource.Kind => "gmail";

    async Task<SentinelSourceBatch> ISentinelSource.ReadAsync(
        string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct)
    {
        var position = ParseSentinelCursor(cursor);
        return await WithSentinelAccessAsync(async accessToken =>
        {
            var profile = await ReadSentinelProfileAsync(accessToken, ct);
            if (position is null || position.Account != profile.Account)
                return new SentinelSourceBatch(SerializeSentinelCursor(profile), [], Rebaselined: position is not null);

            try
            {
                try
                {
                    return await ReadSentinelHistoryAsync(position, accessToken, ct);
                }
                catch (EmailProviderException error) when (position.PageToken is not null &&
                    error.Code == "invalid_tool_arguments")
                {
                    // A stale page token can be replayed from its original Gmail history ID.
                    // Observations retain their IDs, so the persisted engine deduplicates the replay.
                    return await ReadSentinelHistoryAsync(position with { PageToken = null, Offset = 0 }, accessToken, ct);
                }
            }
            catch (EmailProviderException error) when (error.Code == "email_not_found")
            {
                // The watch has no trustworthy history before this watermark. Future changes
                // are still observed, and a backlog of old email does not become new alerts.
                return new SentinelSourceBatch(SerializeSentinelCursor(profile), [], Rebaselined: true);
            }
        }, ct);
    }

    async Task<SentinelObservation?> ISentinelSource.RecheckAsync(SentinelObservation prior, CancellationToken ct)
    {
        return await WithSentinelAccessAsync<SentinelObservation?>(async accessToken =>
        {
            var profile = await ReadSentinelProfileAsync(accessToken, ct);
            var prefix = profile.Account + ":";
            if (!prior.ThreadKey.StartsWith(prefix, StringComparison.Ordinal))
                throw SentinelAccessError("gmail_reauthorization_required");
            var threadId = prior.ThreadKey[prefix.Length..];
            if (!ValidGmailId(threadId))
                throw new SentinelSourceException("gmail_invalid_response");

            GmailThreadResponse? thread;
            try
            {
                thread = await SendGmailAsync<GmailThreadResponse>(HttpMethod.Get,
                    $"{SentinelGmailRoot}/threads/{Uri.EscapeDataString(threadId)}?format=full",
                    accessToken, null, ct);
            }
            catch (EmailProviderException error) when (error.Code == "email_not_found")
            {
                return null;
            }
            if (thread is null || thread.Id != threadId || thread.Messages is null)
                throw new SentinelSourceException("gmail_invalid_response");

            var recent = thread.Messages.Where(IsSentinelMessage)
                .OrderBy(message => SentinelMessageDate(message))
                .TakeLast(SentinelThreadContextMessages).ToArray();
            if (recent.Length == 0)
                return null;

            var latest = recent[^1];
            if (recent.Any(message => !ValidGmailId(message.Id) || message.ThreadId != threadId))
                throw new SentinelSourceException("gmail_invalid_response");
            var evidence = string.Join("\n\n", recent.Reverse().Select(message =>
                $"{SentinelMessageDate(message):O} | {Truncate(GetHeader(message, "From") ?? "", 300)}\n" +
                SentinelMessageText(message, SentinelBodyLimit / SentinelThreadContextMessages)));
            return MapSentinelObservation(profile.Account, latest, prefix + latest.Id!,
                Truncate(evidence, SentinelBodyLimit), isStateOnly: false);
        }, ct);
    }

    private async Task<SentinelSourceBatch> ReadSentinelHistoryAsync(
        GmailSentinelCursor position, string accessToken, CancellationToken ct)
    {
        var path = $"{SentinelGmailRoot}/history?startHistoryId={Uri.EscapeDataString(position.HistoryId)}" +
            $"&maxResults={SentinelHistoryPageSize}&historyTypes=messageAdded&historyTypes=labelAdded&historyTypes=labelRemoved";
        if (position.PageToken is not null)
            path += $"&pageToken={Uri.EscapeDataString(position.PageToken)}";
        var page = await SendGmailAsync<GmailSentinelHistoryPage>(HttpMethod.Get, path, accessToken, null, ct);
        if (page is null || !ValidHistoryId(page.HistoryId) || !ValidPageToken(page.NextPageToken) ||
            (page.NextPageToken is not null && page.NextPageToken == position.PageToken))
            throw new SentinelSourceException("gmail_invalid_response");

        var changes = GmailSentinelChanges(page.History ?? []).ToArray();
        if (position.Offset > changes.Length)
            throw new SentinelSourceException("gmail_invalid_cursor");
        var take = Math.Min(SentinelDetailsPerRun, changes.Length - position.Offset);
        var observations = new List<SentinelObservation>(take);
        var spamIds = new List<string>();
        foreach (var change in changes.Skip(position.Offset).Take(take))
        {
            GmailMessageResponse message;
            try
            {
                message = await GetMessageAsync(change.MessageId,
                    change.IsStateOnly ? "metadata" : "full", accessToken, ct);
            }
            catch (EmailProviderException error) when (error.Code == "email_not_found")
            {
                // A Gmail message can disappear between the history and detail reads.
                continue;
            }

            if (message.Id != change.MessageId || !ValidGmailId(message.ThreadId))
                throw new SentinelSourceException("gmail_invalid_response");
            if (change.IsSpam)
            {
                if (message.LabelIds?.Contains("SPAM", StringComparer.Ordinal) == true) spamIds.Add(change.MessageId);
                continue;
            }
            if (!IsSentinelMessage(message))
                continue;

            var observationId = change.IsStateOnly
                ? $"{position.Account}:label:{change.HistoryId}:{change.MessageId}"
                : $"{position.Account}:{change.MessageId}";
            observations.Add(MapSentinelObservation(position.Account, message, observationId,
                change.IsStateOnly ? "" : SentinelMessageText(message, SentinelBodyLimit), change.IsStateOnly));
        }

        if (position.Offset + take < changes.Length)
            return new(SerializeSentinelCursor(position with { Offset = position.Offset + take }), observations, HasMore: true, SpamMessageIds: spamIds);
        if (page.NextPageToken is not null)
            return new(SerializeSentinelCursor(position with { PageToken = page.NextPageToken, Offset = 0 }), observations, HasMore: true, SpamMessageIds: spamIds);
        return new(SerializeSentinelCursor(new(position.Account, page.HistoryId!, null, 0)), observations, SpamMessageIds: spamIds);
    }

    private static IEnumerable<GmailSentinelChange> GmailSentinelChanges(
        IReadOnlyList<GmailSentinelHistoryRecord> history)
    {
        var seenMessages = new HashSet<string>(StringComparer.Ordinal);
        var seenLabelChanges = new HashSet<(string HistoryId, string MessageId)>();
        var seenSpamChanges = new HashSet<(string HistoryId, string MessageId)>();
        foreach (var record in history)
        {
            if (!ValidHistoryId(record.Id))
                throw new SentinelSourceException("gmail_invalid_response");
            foreach (var entry in record.MessagesAdded ?? [])
            {
                if (!ValidGmailId(entry.Message?.Id))
                    throw new SentinelSourceException("gmail_invalid_response");
                if (seenMessages.Add(entry.Message!.Id!))
                    yield return new(record.Id!, entry.Message.Id!, false);
            }
            foreach (var entry in (record.LabelsAdded ?? []).Concat(record.LabelsRemoved ?? []))
            {
                if (entry.LabelIds?.Contains("UNREAD", StringComparer.Ordinal) != true)
                    continue;
                if (!ValidGmailId(entry.Message?.Id))
                    throw new SentinelSourceException("gmail_invalid_response");
                if (seenLabelChanges.Add((record.Id!, entry.Message!.Id!)))
                    yield return new(record.Id!, entry.Message.Id!, true);
            }
            // A spam mark, by Aegis or by the owner in Gmail, is read on its own to mute the sender.
            foreach (var entry in record.LabelsAdded ?? [])
            {
                if (entry.LabelIds?.Contains("SPAM", StringComparer.Ordinal) != true) continue;
                if (!ValidGmailId(entry.Message?.Id))
                    throw new SentinelSourceException("gmail_invalid_response");
                if (seenSpamChanges.Add((record.Id!, entry.Message!.Id!)))
                    yield return new(record.Id!, entry.Message.Id!, true, IsSpam: true);
            }
        }
    }

    private async Task<GmailSentinelCursor> ReadSentinelProfileAsync(string accessToken, CancellationToken ct)
    {
        var profile = await SendGmailAsync<GmailSentinelProfile>(HttpMethod.Get,
            $"{SentinelGmailRoot}/profile?fields=emailAddress,historyId", accessToken, null, ct);
        if (profile?.EmailAddress is not { Length: > 0 and <= 320 } mailbox ||
            string.IsNullOrWhiteSpace(mailbox) || !ValidHistoryId(profile.HistoryId))
            throw new SentinelSourceException("gmail_invalid_response");

        // Mailbox IDs are private, and Gmail history positions are mailbox-specific.
        var account = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mailbox.Trim().ToLowerInvariant())))
            .ToLowerInvariant();
        return new(account, profile.HistoryId!, null, 0);
    }

    private async Task<T> WithSentinelAccessAsync<T>(Func<string, Task<T>> read, CancellationToken ct)
    {
        try
        {
            return await read(await GetAccessTokenAsync(ct));
        }
        catch (EmailNotConnectedException)
        {
            throw SentinelAccessError("gmail_not_connected");
        }
        catch (GoogleScopeMissingException)
        {
            throw SentinelAccessError("gmail_reauthorization_required");
        }
        catch (EmailConnectionException error)
        {
            throw SentinelAccessError(error.Code switch
            {
                "email_not_connected" or "not_connected" => "gmail_not_connected",
                "temporary_failure" or "google_temporarily_unavailable" => "gmail_unavailable",
                _ => "gmail_reauthorization_required"
            });
        }
        catch (EmailProviderException error)
        {
            throw SentinelAccessError(error.Code switch
            {
                "email_scope_missing" or "email_authentication_failed" or "email_access_denied" => "gmail_reauthorization_required",
                "email_api_disabled" => "gmail_api_disabled",
                "email_not_found" or "invalid_tool_arguments" => "gmail_invalid_response",
                _ => "gmail_unavailable"
            });
        }
        catch (HttpRequestException)
        {
            throw new SentinelSourceException("gmail_unavailable");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SentinelSourceException("gmail_unavailable");
        }
        catch (Exception error) when (error is not SentinelSourceException &&
            error is JsonException or FormatException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            throw new SentinelSourceException("gmail_invalid_response");
        }
    }

    private SentinelSourceException SentinelAccessError(string code)
    {
        if (code is not ("gmail_not_connected" or "gmail_reauthorization_required"))
            return new SentinelSourceException(code);

        Uri? reconnectUrl = null;
        try { reconnectUrl = GmailConnectionService.CreateConnectLink(options.Value); }
        catch (EmailConnectionException) { }
        return new SentinelSourceException(code, new("Gmail", reconnectUrl));
    }

    private static SentinelObservation MapSentinelObservation(string account, GmailMessageResponse message,
        string id, string text, bool isStateOnly) =>
        new(id, $"{account}:{message.ThreadId}", SentinelMessageDate(message) ?? DateTimeOffset.UtcNow,
            Truncate(GetHeader(message, "Subject") ?? "", 500), Truncate(GetHeader(message, "From") ?? "", 300), text,
            message.LabelIds is null ? null : !message.LabelIds.Contains("UNREAD", StringComparer.Ordinal),
            $"https://mail.google.com/mail/#all/{Uri.EscapeDataString(message.ThreadId!)}", isStateOnly);

    private static DateTimeOffset? SentinelMessageDate(GmailMessageResponse message) =>
        ParseInternalDate(message.InternalDate) ?? ParseHeaderDate(GetHeader(message, "Date"));

    private static bool IsSentinelMessage(GmailMessageResponse message) =>
        message.LabelIds?.Any(label => label is "SENT" or "DRAFT" or "SPAM" or "TRASH") != true;

    private static string SentinelMessageText(GmailMessageResponse message, int limit)
    {
        var text = ExtractBodyText(message.Payload);
        return Truncate(string.IsNullOrWhiteSpace(text) ? message.Snippet ?? "" : text, limit);
    }

    private static GmailSentinelCursor? ParseSentinelCursor(string? value)
    {
        if (value is null)
            return null;
        if (value.Length <= 4096)
        {
            try
            {
                var cursor = JsonSerializer.Deserialize<GmailSentinelCursor>(value);
                if (cursor is not null && cursor.Account is { Length: 64 } &&
                    cursor.Account.All(char.IsAsciiHexDigit) && ValidHistoryId(cursor.HistoryId) &&
                    ValidPageToken(cursor.PageToken) && cursor.Offset >= 0)
                    return cursor;
            }
            catch (JsonException) { }
        }
        throw new SentinelSourceException("gmail_invalid_cursor");
    }

    private static string SerializeSentinelCursor(GmailSentinelCursor cursor) => JsonSerializer.Serialize(cursor);
    private static bool ValidHistoryId(string? value) => value is { Length: > 0 and <= 20 } && value.All(char.IsAsciiDigit);
    private static bool ValidGmailId(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    private static bool ValidPageToken(string? value) => value is null ||
        (value is { Length: > 0 and <= 1024 } && value.All(character => char.IsAscii(character) && !char.IsControl(character)));

    private sealed record GmailSentinelCursor(string Account, string HistoryId, string? PageToken, int Offset);
    private sealed record GmailSentinelProfile(string? EmailAddress, string? HistoryId);
    private sealed record GmailSentinelHistoryPage(string? HistoryId, string? NextPageToken, IReadOnlyList<GmailSentinelHistoryRecord>? History);
    private sealed record GmailSentinelHistoryRecord(string? Id, IReadOnlyList<GmailSentinelMessageAdded>? MessagesAdded,
        IReadOnlyList<GmailSentinelLabelChange>? LabelsAdded, IReadOnlyList<GmailSentinelLabelChange>? LabelsRemoved);
    private sealed record GmailSentinelMessageReference(string? Id);
    private sealed record GmailSentinelMessageAdded(GmailSentinelMessageReference? Message);
    private sealed record GmailSentinelLabelChange(GmailSentinelMessageReference? Message, IReadOnlyList<string>? LabelIds);
    private sealed record GmailSentinelChange(string HistoryId, string MessageId, bool IsStateOnly, bool IsSpam = false);
}
