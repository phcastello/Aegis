// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Sentinels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aegis.Api.Controllers;

/// <summary>What the initiative has gone through and investigated, for the settings screen. Read-only; the same data the chat tool reads.</summary>
[ApiController]
[Route("api/nodes/settings/initiative")]
[Authorize(Policy = "NodeManagement")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InitiativeController(ISentinelService sentinels) : ControllerBase
{
    [HttpGet]
    public async Task<InitiativeScreen> Get(CancellationToken ct)
    {
        var initiative = (await sentinels.ListAsync(ct)).FirstOrDefault(view => view.Sources.Contains("initiative"));
        if (initiative is null) return new("none", null);
        return new(initiative.State, await sentinels.InitiativeStatusAsync(initiative.Id, ct));
    }
}

/// <summary>State is "none" (never turned on) or the sentinel's own state ("active", "paused"...). Status is null until the first round.</summary>
public sealed record InitiativeScreen(string State, InitiativeStatus? Status);
