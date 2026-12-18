// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public interface IPrimaryConversation
{
    Task<Guid> GetOrCreateAsync(CancellationToken cancellationToken);
}
