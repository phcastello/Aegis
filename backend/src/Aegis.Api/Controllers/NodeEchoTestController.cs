// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Api.Nodes;
using Aegis.Application.Voice;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aegis.Api.Controllers;

/// <summary>Her own voice reading one of the fixed texts of the "Teste de eco", from the local voice service. Nothing is stored.</summary>
[ApiController, Route("api/nodes/me/echo-tests"), Authorize(Policy = "NodeManagement")]
[ServiceFilter(typeof(NodeApiFilter)), EnableRateLimiting("node-wake-dataset")]
public sealed class NodeEchoTestController(IAegisSpeechClient speech) : ControllerBase
{
    public const long MaximumBytes = 24_000L * 2 * 180;

    [HttpGet("reading/{part}")]
    public async Task<IActionResult> Reading(string part, CancellationToken ct)
    {
        var text = EchoTestReading.Text(part);
        if (text is null) return NotFound(new { code = "echo_reading_unknown" });
        var nativeId = NativeSpeechRequestId.Create();
        var done = false;
        try
        {
            await using var upstream = await speech.StreamSpeechAsync(new SpeechRequest(Guid.NewGuid(), Guid.NewGuid(), nativeId, text, Guid.Empty), ct);
            using var all = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await upstream.Stream.ReadAsync(buffer, ct)) > 0)
            {
                if (all.Length + read > MaximumBytes) throw new HttpRequestException("Excessive PCM response.");
                all.Write(buffer, 0, read);
            }
            if (all.Length == 0 || all.Length % 2 != 0) throw new HttpRequestException("Incomplete PCM response.");
            done = true;
            Response.Headers["X-Aegis-Sample-Rate"] = upstream.Format.SampleRate.ToString();
            Response.Headers["X-Aegis-Channels"] = upstream.Format.Channels.ToString();
            Response.Headers.CacheControl = "no-store";
            return File(all.ToArray(), "application/octet-stream");
        }
        catch (TimeoutException) { return StatusCode(StatusCodes.Status504GatewayTimeout, new { code = "echo_reading_timeout" }); }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException)
        { return StatusCode(StatusCodes.Status503ServiceUnavailable, new { code = "echo_reading_unavailable" }); }
        finally { if (!done) await speech.CancelAsync(nativeId, CancellationToken.None); }
    }
}
