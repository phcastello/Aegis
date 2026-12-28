// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;
namespace Aegis.Api.Nodes;
public static class NodeApiServices
{
    public static IServiceCollection AddNodeApi(this IServiceCollection services, IConfiguration? configuration = null)
    {
        // ASP.NET otherwise promotes a single registered scheme to the implicit default.
        // Node credentials are opt-in through NodeManagement, never generic tool authorization.
        AppContext.SetSwitch("Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme", true);
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, NodeAuthenticationHandler>(NodeAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorization(options => options.AddPolicy("NodeManagement", policy =>
            policy.AddAuthenticationSchemes(NodeAuthenticationHandler.SchemeName).RequireAuthenticatedUser()));
        services.AddScoped<NodeApiFilter>();
        services.AddSingleton<WakeDatasetStore>();
        services.AddScoped<MusicTestStore>();
        services.AddSingleton<VoiceActivationArbiter>();
        services.AddHostedService<VoiceActivationArbiter>(p => p.GetRequiredService<VoiceActivationArbiter>());
        services.AddDataProtection();
        services.Configure<Aegis.Infrastructure.Nodes.NodeFcmOptions>(configuration?.GetSection("NodeFcm") ?? new ConfigurationBuilder().Build().GetSection("NodeFcm"));
        services.AddSingleton<Aegis.Infrastructure.Nodes.INodeFcmCredentials, Aegis.Infrastructure.Nodes.NodeFcmCredentials>();
        services.AddScoped<Aegis.Infrastructure.Nodes.NodePushRegistrations>();
        services.AddScoped<Aegis.Application.Nodes.INodePushRegistrations>(p => p.GetRequiredService<Aegis.Infrastructure.Nodes.NodePushRegistrations>());
        services.AddScoped<Aegis.Application.Nodes.INodeBackgroundAvailability>(p => p.GetRequiredService<Aegis.Infrastructure.Nodes.NodePushRegistrations>());
        services.AddScoped<Aegis.Application.Nodes.INodePushNotifications, Aegis.Infrastructure.Nodes.NodeFcmTransport>();
        services.AddScoped<Aegis.Application.Nodes.INodePushDomainSignals, Aegis.Infrastructure.Nodes.NodeFcmTransport>();
        services.AddScoped<Aegis.Application.Nodes.INodePushAnswerStatus, Aegis.Infrastructure.Nodes.NodeFcmTransport>();
        services.AddScoped<Aegis.Application.Nodes.INodeDomainSignals, Aegis.Application.Nodes.NodeDomainSignals>();
        services.AddScoped<Aegis.Application.Nodes.INodeNotificationDispatcher, Aegis.Application.Nodes.NodeNotificationDispatcher>();
        services.AddHttpClient("node-fcm", c => c.Timeout = TimeSpan.FromSeconds(8));
        services.AddScoped<Aegis.Application.Nodes.INodeTargetResolver, Aegis.Application.Nodes.NodeTargetResolver>();
        services.AddOptions<Transport.NodeTransportOptions>().Configure(options => configuration?.GetSection("NodeTransport").Bind(options))
            .Validate(o => o.IsValid(), "Invalid NodeTransport limits.").ValidateOnStart();
        services.AddSingleton<Transport.NodeConnectionRegistry>();
        services.AddSingleton<Transport.ConversationChangeDispatcher>();
        services.AddSingleton<Aegis.Application.Chat.IConversationChangePublisher>(p => p.GetRequiredService<Transport.ConversationChangeDispatcher>());
        services.AddHostedService<Transport.ConversationChangeDispatcher>(p => p.GetRequiredService<Transport.ConversationChangeDispatcher>());
        services.AddSingleton<Aegis.Application.Nodes.INodeLiveNotifications>(p => p.GetRequiredService<Transport.NodeConnectionRegistry>());
        services.AddSingleton<Aegis.Application.Nodes.INodeLiveDomainSignals>(p => p.GetRequiredService<Transport.NodeConnectionRegistry>());
        services.AddSingleton<Aegis.Application.Nodes.INodeConnections>(p => p.GetRequiredService<Transport.NodeConnectionRegistry>());
        services.AddSingleton<Aegis.Api.Controllers.NodeHandshakeCapacity>();
        services.AddSingleton<Aegis.Api.Controllers.RealtimeTranscriptionCapacity>();
        services.AddHostedService<Transport.NodeConnectionWatchdog>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.OnRejected = async (context, ct) => {
                context.HttpContext.Response.Headers.RetryAfter = "60";
                await context.HttpContext.Response.WriteAsJsonAsync(new { code = "node_rate_limited", error = "Muitas tentativas. Aguarde um minuto antes de tentar novamente." }, ct);
            };
            options.AddPolicy("node-connect", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions {
                    PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("node-pairing", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions {
                    PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("node-notifications", context => RateLimitPartition.GetFixedWindowLimiter(context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unauthenticated", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("node-voice-activation", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unauthenticated", _ => new FixedWindowRateLimiterOptions {
                    PermitLimit = 90, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("node-codes", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unauthenticated", _ => new FixedWindowRateLimiterOptions {
                    PermitLimit = 3, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("node-wake-dataset", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unauthenticated", _ => new FixedWindowRateLimiterOptions {
                    PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            // A shared budget for anonymous establishment also prevents bypass by rotating IPs.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Request.Path.StartsWithSegments("/api/nodes/pair")
                    ? RateLimitPartition.GetFixedWindowLimiter("node-establishment", _ => new FixedWindowRateLimiterOptions {
                        PermitLimit = 100, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
                    : context.Request.Path.StartsWithSegments("/api/nodes/connect")
                    ? RateLimitPartition.GetFixedWindowLimiter("node-handshake", _ => new FixedWindowRateLimiterOptions {
                        PermitLimit = 200, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
                    : RateLimitPartition.GetNoLimiter("other"));
        });
        return services;
    }
}
