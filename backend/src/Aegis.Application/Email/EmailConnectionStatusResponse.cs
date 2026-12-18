// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Email;

public sealed record EmailConnectionStatusResponse(
    bool IsConnected,
    string? Provider,
    string? EmailAddress,
    string? Scopes,
    DateTimeOffset? ConnectedAt);
