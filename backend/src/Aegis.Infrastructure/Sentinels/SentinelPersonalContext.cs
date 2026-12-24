// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net.Mail;
using System.Text.RegularExpressions;
using Aegis.Application.Memory;
using Aegis.Application.Prompts;
using Aegis.Application.Sentinels;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Sentinels;

public sealed record SentinelContextItem(string Source, string Text, DateTimeOffset? At = null);

public interface ISentinelPersonalContext
{
    // memoryOnly: only the common memory (claims flag on), for decisions that do not get the owner's instructions or activity.
    Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now, CancellationToken ct,
        bool memoryOnly = false);
}

public sealed class SentinelPersonalContext(AegisDbContext db, IOwnerInstructions ownerInstructions,
    IMemoryStore memories, MemoryAutoContextOptions memoryOptions, MemoryClaimRetriever? claims = null,
    MemoryAutomaticOptions? automatic = null) : ISentinelPersonalContext
{
    private const int MemoryLimit = 3;

    // This service is scoped to one worker run. Reuse the bounded local snapshot
    // across messages, and select relevant snippets separately for each one.
    private InstructionSettings? instructions;
    private SentinelContextItem[]? activity;

    public async Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now,
        CancellationToken ct, bool memoryOnly = false)
    {
        var context = new List<SentinelContextItem>();
        if (!memoryOnly)
        {
            instructions ??= await ownerInstructions.ReadAsync(ct);
            if (!string.IsNullOrWhiteSpace(instructions.Text))
                context.Add(new("owner_instructions", Limit(instructions.Text, 800)));
        }

        var subject = Limit(observation.Subject, 240);
        var snippet = Limit(observation.Text, 900);
        var query = subject + " " + snippet;
        var terms = MemoryQueryTerms.Stems(query).Where(IsUsefulTerm).ToHashSet(StringComparer.Ordinal);
        if (terms.Count == 0) return context;

        // Claims flag on: the common memory is the claim retriever's qualified lines (automatic recall, so "do not bring up" holds).
        if (automatic?.ClaimsEnabled == true && claims is not null)
        {
            var memory = await claims.BuildAutomaticContextResultAsync(query, [], ct);
            if (!string.IsNullOrEmpty(memory.Text)) context.Add(new("common_memory", memory.Text, now));
        }
        else if (!memoryOnly && memoryOptions.Enabled)
        {
            var search = string.Join(" ", MemoryQueryTerms.SqlTokens(query).Where(IsUsefulTerm));
            if (search.Length > 0)
            {
                var relevant = await memories.SearchAsync(search, MemoryLimit, now, ct);
                // A broad search can reject a shared term that appears in several memories.
                // The domain label helps prioritize lookup only. It does not authenticate the sender.
                if (SenderSubjectTerm(observation.Sender, subject) is { } term &&
                    !search.Equals(term, StringComparison.OrdinalIgnoreCase) &&
                    relevant.Count(record => ContainsExactTerm(record.Content, term)) < 2)
                {
                    var related = await memories.SearchAsync(term, MemoryLimit, now, ct);
                    relevant = related.Concat(relevant).DistinctBy(m => m.Id).Take(MemoryLimit).ToArray();
                }
                context.AddRange(relevant.Select(m =>
                    new SentinelContextItem("valid_memory", Limit(m.Content, 400), m.ValidFrom ?? m.CreatedAt)));
            }
        }

        if (memoryOnly) return context;

        activity ??= await ReadRecentActivityAsync(now, ct);
        var subjectTerms = MemoryQueryTerms.Stems(subject);
        var matched = activity.Select(item =>
        {
            var words = MemoryQueryTerms.Stems(item.Text);
            return new { Item = item, Score = words.Count(terms.Contains),
                DistinctiveSubject = words.Any(word => word.Length >= 8 && subjectTerms.Contains(word)) };
        });
        context.AddRange(matched.Where(x => x.Score >= 2 || x.DistinctiveSubject)
            .OrderByDescending(x => x.Score).ThenByDescending(x => x.Item.At)
            .DistinctBy(x => x.Item.Text, StringComparer.OrdinalIgnoreCase).Take(3).Select(x => x.Item));
        return context;
    }

    private async Task<SentinelContextItem[]> ReadRecentActivityAsync(DateTimeOffset now, CancellationToken ct)
    {
        var recentCutoff = now.AddDays(-30);
        var upcomingLimit = now.AddDays(45);
        var messages = await db.ChatMessages.AsNoTracking().Where(message => message.Role == ChatRoles.User && !db.MemoryContextExclusions.Any(x => x.MessageId == message.Id) &&
                message.CreatedAt >= recentCutoff && message.Conversation != null && message.Conversation.DeletedAt == null)
            .OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id).Take(80)
            .Select(message => new { Text = message.Content.Length <= 450 ? message.Content : message.Content.Substring(0, 450),
                message.CreatedAt }).ToArrayAsync(ct);
        var reminders = await db.Reminders.AsNoTracking().Where(reminder => reminder.Status == ReminderStatus.Scheduled &&
                reminder.DueAtUtc >= now && reminder.DueAtUtc <= upcomingLimit)
            .OrderBy(reminder => reminder.DueAtUtc).ThenBy(reminder => reminder.Id).Take(40)
            .Select(reminder => new { reminder.Text, reminder.DueAtUtc }).ToArrayAsync(ct);
        return messages.Select(message => new SentinelContextItem("recent_user_statement", message.Text.Trim(), message.CreatedAt))
            .Concat(reminders.Select(reminder => new SentinelContextItem("scheduled_reminder", Limit(reminder.Text, 350), reminder.DueAtUtc)))
            .ToArray();
    }

    private static bool IsUsefulTerm(string term) => term.Length is >= 3 and <= 36 && term.Any(char.IsLetter);

    private static string? SenderSubjectTerm(string sender, string subject)
    {
        if (!MailAddress.TryCreate(sender, out var address)) return null;
        var labels = address.Host.Split('.');
        if (labels.Length < 2) return null;
        var term = labels[^2];
        return term.Length is >= 7 and <= 36 && term.All(char.IsAsciiLetterOrDigit) &&
            term.Any(char.IsAsciiLetter) && ContainsExactTerm(subject, term) ? term : null;
    }

    private static bool ContainsExactTerm(string text, string term) => Regex.IsMatch(text,
        $@"\b{Regex.Escape(term)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Limit(string value, int limit) =>
        (value.Length > limit ? value[..limit] : value).Trim();
}
