// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.RegularExpressions;
using Aegis.Application.Common;
using Aegis.Domain;
using Aegis.Domain.Entities;

namespace Aegis.Application.Email;

public static partial class GmailSenderAddress
{
    // Accepts "Name <a@b.c>" or "a@b.c"; returns the exact lowercase address or null.
    public static string? Parse(string? from)
    {
        if (string.IsNullOrWhiteSpace(from)) return null;
        var match = AngleAddressRegex().Match(from);
        var candidate = (match.Success ? match.Groups[1].Value : from).Trim().ToLowerInvariant();
        return IsValid(candidate) ? candidate : null;
    }

    public static bool IsValid(string? address) =>
        address is { Length: >= 3 and <= 320 } && address.Count(c => c == '@') == 1 &&
        !address.StartsWith('@') && !address.EndsWith('@') && !address.Any(char.IsWhiteSpace) &&
        !address.Any(c => c is '<' or '>' or ',' or ';' or '"');

    [GeneratedRegex("<([^<>]+)>")]
    private static partial Regex AngleAddressRegex();
}

// Sender rules are exact addresses. They are read and written in the caller's unit of work.
public sealed class GmailSenderRuleStore(IAegisDbContext dbContext)
{
    public Task<GmailSenderRule?> FindAsync(string address, CancellationToken cancellationToken = default) =>
        dbContext.GetGmailSenderRuleAsync(address, cancellationToken);

    public async Task<string?> GetModeAsync(string address, CancellationToken cancellationToken = default) =>
        (await FindAsync(address, cancellationToken))?.Mode;

    public async Task SetModeAsync(string address, string mode, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var rule = await FindAsync(address, cancellationToken);
        if (rule is null)
        {
            dbContext.AddGmailSenderRule(new GmailSenderRule
            {
                Id = Guid.NewGuid(), SenderAddress = address, Mode = mode, CreatedAt = now, UpdatedAt = now
            });
        }
        else if (rule.Mode != mode)
        {
            rule.Mode = mode;
            rule.UpdatedAt = now;
        }
    }

    // A mute never weakens an existing block.
    public async Task MuteAsync(string address, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(address, cancellationToken) is null)
            await SetModeAsync(address, GmailSenderRuleModes.Mute, cancellationToken);
    }

    public async Task RemoveAsync(string address, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(address, cancellationToken) is { } rule)
            dbContext.RemoveGmailSenderRule(rule);
    }

    public Task<IReadOnlyList<GmailSenderRule>> ListAsync(CancellationToken cancellationToken = default) =>
        dbContext.GetGmailSenderRulesAsync(cancellationToken);
}
