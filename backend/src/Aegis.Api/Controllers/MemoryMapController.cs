// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Microsoft.AspNetCore.Mvc;
namespace Aegis.Api.Controllers;
// Read-only map of the active memory. Same access as ChatController: no extra policy.
[ApiController]
[Route("api/memory/map")]
public sealed class MemoryMapController(MemoryMapService maps) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<MemoryMapResponse>> Get(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await maps.GetAsync(ct));
    }
}
