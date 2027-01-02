// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Api.Nodes;
using Aegis.Application.Trips;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace Aegis.Api.Controllers;

// The Trip screen: read-only list (the app keeps the last answer for offline use) and Delete. Corrections are spoken to the assistant.
[ApiController, Route("api/nodes/trips"), Authorize(Policy = "NodeManagement"), ServiceFilter(typeof(NodeApiFilter)), RequestSizeLimit(1024)]
public sealed class TripsController(TripService trips, TimeProvider clock) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List(CancellationToken ct) => Ok(new { generatedAt = clock.GetUtcNow(), trip = await trips.ShowAsync(null, ct, 100) });

    [HttpDelete("{itemId:guid}")] public async Task<IActionResult> Remove(Guid itemId, CancellationToken ct) => Ok(await trips.RemoveAsync([itemId], null, ct));
}
