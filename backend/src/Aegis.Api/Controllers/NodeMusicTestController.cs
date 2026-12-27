// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Security.Claims;
using System.Text.Json;
using Aegis.Api.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aegis.Api.Controllers;

[ApiController, Route("api/nodes/me/music-tests"), Authorize(Policy = "NodeManagement")]
[ServiceFilter(typeof(NodeApiFilter)), EnableRateLimiting("node-wake-dataset"), RequestSizeLimit(MusicTestStore.MaximumBytes)]
public sealed class NodeMusicTestController(MusicTestStore store) : ControllerBase
{
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Put(Guid id, JsonElement body, CancellationToken ct)
    {
        await store.SaveAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), id, body, ct);
        return NoContent();
    }
}
