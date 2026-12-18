// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Runtime;

public interface IRuntimeContextProvider
{
    Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default);
}
