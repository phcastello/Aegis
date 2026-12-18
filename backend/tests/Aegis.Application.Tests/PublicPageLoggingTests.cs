// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net;
using Aegis.Application.Tools;
using Aegis.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class PublicPageLoggingTests
{
    [Fact]
    public async Task PageClientFromDependencyInjectionDoesNotLogFullUrl()
    {
        var logs = new CapturingLoggerProvider();
        var primary = new StubHandler();
        var services = new ServiceCollection()
            .AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddInfrastructure(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AegisDatabase"] = "Host=unused;Database=unused" })
                .Build());
        // Replaces only the transport; the logging handlers added by the factory still run around it.
        services.ConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = primary));
        using var root = services.BuildServiceProvider();
        using var client = root.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IPublicPageReader));

        using var response = await client.GetAsync("https://public.example.org/caminho?busca=segredo");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(primary.Requests);
        Assert.DoesNotContain(logs.Messages, message => message.Contains("segredo", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains("/caminho", StringComparison.Ordinal));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(CapturingLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => provider.Messages.Add(formatter(state, exception));
    }
}
