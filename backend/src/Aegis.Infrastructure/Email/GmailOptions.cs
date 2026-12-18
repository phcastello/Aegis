// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Infrastructure.Email;

public sealed class GmailOptions
{
    public const string DefaultScope = Aegis.Application.Google.GoogleScopes.Combined;

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    public string? RedirectUri { get; set; }

    // Public browser origin, independent of the API OAuth callback origin.
    public string PublicAppUrl { get; set; } = "http://localhost:5173";

    public string Scopes { get; set; } = DefaultScope;

    public string SuccessRedirectPath { get; set; } = "/?email=connected";

    public string FailureRedirectPath { get; set; } = "/?email=connect_failed";

    public int MaxEmailsPerManualBriefing { get; set; } = 30;

    public int MaxEmailsToReadPerBriefing { get; set; } = 15;

    public int MaxEmailBriefingBodyChars { get; set; } = 500;

    public int MaxEmailFullBodyChars { get; set; } = 50000;

    public int EmailBriefingLookbackDays { get; set; } = 7;
}
