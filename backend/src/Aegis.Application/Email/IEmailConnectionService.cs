// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Email;

public interface IEmailConnectionService
{
    Task<EmailConnectionStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default);

    Task<EmailAuthorizationResponse> CreateConnectLinkAsync(CancellationToken cancellationToken = default);

    Task<EmailAuthorizationResponse> CreateAuthorizationUrlAsync(CancellationToken cancellationToken = default);

    Task HandleOAuthCallbackAsync(
        string code,
        string? state,
        CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
