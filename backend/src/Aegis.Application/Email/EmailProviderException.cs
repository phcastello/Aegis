// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Email;

public sealed class EmailProviderException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
