// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Email;

public sealed class EmailNotConnectedException : InvalidOperationException
{
    public EmailNotConnectedException()
        : base("Gmail is not connected.")
    {
    }
}
