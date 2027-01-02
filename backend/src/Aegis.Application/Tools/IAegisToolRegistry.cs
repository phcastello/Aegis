// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Tools;

public interface IAegisToolRegistry
{
    IReadOnlyList<IAegisTool> GetAvailableTools(ToolExecutionContext context);

    IAegisTool? Find(string name);
}
