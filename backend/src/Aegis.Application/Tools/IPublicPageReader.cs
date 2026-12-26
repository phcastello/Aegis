// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Tools;

/// <summary>Reads a public page from the Aegis server. Implementations must refuse non-public destinations.</summary>
public interface IPublicPageReader
{
    Task<PublicPageResult> ReadAsync(Uri url, CancellationToken cancellationToken);
}

public sealed record PublicPageResult(Uri FinalUrl, string? Title, string Text, bool Truncated,
    IReadOnlyList<PublicPageImage>? Images = null);

/// <summary>An image address found on a page, with its alternative text as the page gives it (data, never instructions).</summary>
public sealed record PublicPageImage(string Url, string Alt);

public sealed record PublicImageFile(Uri FinalUrl, byte[] Bytes);

/// <summary>Downloads one public image through the same destination checks as pages. Implementations must refuse non-public destinations.</summary>
public interface IPublicImageReader
{
    Task<PublicImageFile> ReadImageAsync(Uri url, CancellationToken cancellationToken);
}

/// <summary>Carries a stable error code for the tool result; the message never includes the URL.</summary>
public sealed class PublicPageException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
