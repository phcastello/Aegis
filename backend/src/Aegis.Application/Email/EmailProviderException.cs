// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Email;

public sealed class EmailProviderException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
