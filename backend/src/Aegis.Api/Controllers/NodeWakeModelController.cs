// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Api.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aegis.Api.Controllers;

/// <summary>Hands the private activation detector to a paired node. The repository and installers never carry it.</summary>
[ApiController, Route("api/nodes/wake-model"), Authorize(Policy = "NodeManagement")]
[ServiceFilter(typeof(NodeApiFilter)), EnableRateLimiting("node-wake-dataset")]
public sealed class NodeWakeModelController(WakeDatasetStore store) : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        Response.Headers.CacheControl = "no-store";
        return PhysicalFile(store.ModelFile(), "application/zip");
    }
}
