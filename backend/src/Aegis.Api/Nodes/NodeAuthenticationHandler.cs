// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Diagnostics;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Aegis.Application.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
namespace Aegis.Api.Nodes;

public sealed class NodeAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, INodeRegistry nodes) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AegisNode";
    public const string TargetPriorityClaim = "aegis_node_target_priority";
    // Per-request duration only, never a credential or identity. The voice claim
    // controller selectively exposes it after a successful authenticated claim.
    internal static readonly object VoiceAuthenticationTimingKey = new();
    private string failure = "node_authentication_required";
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Path.StartsWithSegments("/api/nodes/connect"))
        {
            using var admission = Context.RequestServices.GetRequiredService<Aegis.Api.Controllers.NodeHandshakeCapacity>().Attempts.AttemptAcquire();
            if (!admission.IsAcquired) { failure = "node_rate_limited"; return AuthenticateResult.Fail("Node handshake rate limited."); }
        }
        var header = Request.Headers.Authorization.ToString();
        if (header.Length > 180 || !header.StartsWith(SchemeName + " ", StringComparison.Ordinal)) return AuthenticateResult.NoResult();
        var measureVoice = HttpMethods.IsPost(Request.Method) && Request.Path.StartsWithSegments("/api/nodes/me/voice-activations/claim");
        var started = measureVoice ? Stopwatch.GetTimestamp() : 0;
        var authentication = await nodes.AuthenticateAsync(header[(SchemeName.Length + 1)..], Context.RequestAborted);
        if (!authentication.Authenticated) { failure = authentication.Error!; return AuthenticateResult.Fail("Node authentication rejected."); }
        if (measureVoice) Context.Items[VoiceAuthenticationTimingKey] = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var claims = new[] { new Claim(ClaimTypes.NameIdentifier, authentication.Node!.Id.ToString()),
            new Claim(TargetPriorityClaim, authentication.Node.TargetPriority.ToString(System.Globalization.CultureInfo.InvariantCulture)) };
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = failure == "node_rate_limited" ? 429 : failure == "node_disabled" ? 403 : 401;
        if (Request.Path.StartsWithSegments("/api/nodes/connect"))
            Logger.LogWarning("Node transport rejected Phase=authentication HttpStatus={HttpStatus} Reason={Reason}", Response.StatusCode, failure);
        Response.Headers["X-Aegis-Node-Error"] = failure;
        Response.Headers.CacheControl = "no-store";
        Response.Headers.WWWAuthenticate = SchemeName;
        return Response.WriteAsJsonAsync(new { code = failure, error = failure switch {
            "node_disabled" => "Este Node está desativado.", "node_revoked" => "A identidade deste Node foi revogada.",
            _ => "Autenticação de Node necessária." } });
    }
}
