// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Observability;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Aegis.Application.Tests;

[CollectionDefinition("LatencyProfileEnvironment", DisableParallelization = true)]
public sealed class LatencyProfileEnvironmentCollection { }

[Collection("LatencyProfileEnvironment")]
public sealed class TurnLatencyProfileTests
{
    private sealed class Logger : ILogger
    {
        public readonly List<string> Messages = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    [Fact]
    public async Task ConsumerScopePreservesCorrelationAndOriginAcrossIteratorYields()
    {
        var previous = Environment.GetEnvironmentVariable("AEGIS_LATENCY_PROFILE");
        Environment.SetEnvironmentVariable("AEGIS_LATENCY_PROFILE", "1");
        try
        {
            var logger = new Logger();
            var turnId = Guid.NewGuid();
            async IAsyncEnumerable<int> Stream()
            {
                using var nested = TurnLatencyProfile.Begin(turnId, logger);
                yield return 1;
                await Task.Yield();
                await TurnLatencyProfile.MeasureAsync("memory.embedding", () => Task.FromResult(1));
                TurnLatencyProfile.Mark("model.first_argument_delta");
                yield return 2;
            }
            // Mirrors the HTTP stream consumer; starting only inside Stream would
            // lose the ambient context when the next MoveNext starts after yield.
            using (TurnLatencyProfile.Begin(turnId, logger))
                await foreach (var item in Stream()) Assert.InRange(item, 1, 2);
            Assert.Single(logger.Messages, message => message.Contains(" chat.enter:"));
            Assert.Single(logger.Messages, message => message.Contains(" chat.exit:"));
            Assert.Contains(logger.Messages, message => message.Contains(" memory.embedding:"));
            Assert.Contains(logger.Messages, message => message.Contains(" model.first_argument_delta:"));
            Assert.All(logger.Messages, message => Assert.Contains(turnId.ToString(), message));
            var count = logger.Messages.Count;
            TurnLatencyProfile.Mark("must_not_escape_scope");
            Assert.Equal(count, logger.Messages.Count);
        }
        finally { Environment.SetEnvironmentVariable("AEGIS_LATENCY_PROFILE", previous); }
    }

    [Fact]
    public void CaptureIsBoundedAndKeepsTheFirstSixtyFourStagesInOrder()
    {
        var names = Enumerable.Range(0, 70).Select(i => "x." + (char)('a' + i % 26) + (char)('a' + i / 26)).ToArray();
        using var scope = TurnLatencyProfile.Begin(Guid.NewGuid(), null, capture: true);
        foreach (var name in names) TurnLatencyProfile.Mark(name);
        var stages = TurnLatencyProfile.Snapshot()!.Stages;
        Assert.Equal(new[] { "chat.enter" }.Concat(names.Take(63)), stages.Select(stage => stage.Stage));
        Assert.All(stages, stage => Assert.Equal(1, stage.N));
        Assert.All(stages, stage => Assert.Null(stage.Count));
    }

    [Fact]
    public async Task ConcurrentMarksAreCountedExactlyAndFoldTools()
    {
        using var scope = TurnLatencyProfile.Begin(Guid.NewGuid(), null, capture: true);
        await Task.WhenAll(Enumerable.Range(0, 1000).Select(_ => Task.Run(() =>
        {
            TurnLatencyProfile.Mark("model.tool_calls", 2);
            TurnLatencyProfile.Measure("tool.secret_tool_name").Dispose();
            TurnLatencyProfile.Measure("stt.provider.secret_provider").Dispose();
        })));
        var stages = TurnLatencyProfile.Snapshot()!.Stages;
        var calls = Assert.Single(stages, stage => stage.Stage == "model.tool_calls");
        Assert.Equal(1000, calls.N);
        Assert.Equal(2000, calls.Count);
        var tool = Assert.Single(stages, stage => stage.Stage == "tool");
        Assert.Equal(1000, tool.N);
        Assert.DoesNotContain(stages, stage => stage.Stage.Contains("secret"));
    }

    [Fact]
    public void WithoutLoggingOrCaptureNoContextIsCreated()
    {
        var previous = Environment.GetEnvironmentVariable("AEGIS_LATENCY_PROFILE");
        Environment.SetEnvironmentVariable("AEGIS_LATENCY_PROFILE", null);
        try
        {
            var logger = new Logger();
            using (TurnLatencyProfile.Begin(Guid.NewGuid(), logger))
            {
                TurnLatencyProfile.Mark("must_not_be_captured");
                Assert.Null(TurnLatencyProfile.Snapshot());
            }
            Assert.Empty(logger.Messages);
        }
        finally { Environment.SetEnvironmentVariable("AEGIS_LATENCY_PROFILE", previous); }
    }
}
