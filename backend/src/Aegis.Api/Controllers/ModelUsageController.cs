// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Runtime;
using Aegis.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aegis.Api.Controllers;

/// <summary>Read-only "Uso de IA" screen of the settings. No limit, no notice, no blocking.</summary>
[ApiController]
[Route("api/nodes/settings/ai-usage")]
[Authorize(Policy = "NodeManagement")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ModelUsageController(AegisDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public Task<ModelUsageReport> Get(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var home = TimeZoneInfo.FindSystemTimeZoneById(RuntimeContextProvider.ReferenceTimeZoneId);
        var local = TimeZoneInfo.ConvertTime(now, home);
        var midnight = new DateTimeOffset(local.Date, home.GetUtcOffset(local.Date));
        return ModelUsageReport.ReadAsync(db, now, midnight, ct);
    }
}
