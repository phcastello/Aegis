// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Tools;

/// <summary>Reads a public page from the Aegis server. Implementations must refuse non-public destinations.</summary>
public interface IPublicPageReader
{
    Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken);
}

public sealed record PublicPageResult(Uri FinalUrl, string? Title, string Text, bool Truncated);

/// <summary>Carries a stable error code for the tool result; the message never includes the URL.</summary>
public sealed class PublicPageException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
