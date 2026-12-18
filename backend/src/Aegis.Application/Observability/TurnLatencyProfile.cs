// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Aegis.Application.Observability;

public sealed record TurnLatencySnapshot(IReadOnlyList<TurnLatencyStage> Stages);

// EndMs: first write of the stage; TotalMs: sum of measured durations; Count: sum of counts, when reported.
public sealed record TurnLatencyStage(string Stage, int EndMs, int TotalMs, int N, long? Count = null);

// Temporary detailed profiling is opt-in. No prompts, audio, provider payloads, or
// personal context are logged, and turn IDs are never metric labels.
public static class TurnLatencyProfile
{
    private sealed record Context(Guid TurnId, ILogger? Logger, long Started, string Component, bool Log, Capture? Capture);
    private static readonly AsyncLocal<Context?> Current = new();
    private sealed class Noop : IDisposable
    {
        public static readonly Noop Instance = new();
        public void Dispose() { }
    }

    public static IDisposable Begin(Guid turnId, ILogger? logger, string component = "chat", bool capture = false)
    {
        var log = logger is not null && Environment.GetEnvironmentVariable("AEGIS_LATENCY_PROFILE") == "1";
        if (!log && !capture)
            return Noop.Instance;
        // An outer HTTP/consumer scope survives async-iterator MoveNext boundaries.
        // Reuse it so every mark in that stream shares the same monotonic origin.
        if (Current.Value is { } active && active.TurnId == turnId && active.Component == component)
            return Noop.Instance;
        var previous = Current.Value;
        var started = Stopwatch.GetTimestamp();
        var context = new Context(turnId, logger, started, component, log, capture ? new Capture(started) : null);
        Current.Value = context;
        Mark(component + ".enter");
        return new Scope(previous, context);
    }

    // Stage timings of the current turn, or null when it was not begun with capture.
    public static TurnLatencySnapshot? Snapshot() => Current.Value?.Capture?.Snapshot();

    public static IDisposable Measure(string stage, Histogram<double>? aggregateSeconds = null)
    {
        var context = Current.Value;
        return context is null && aggregateSeconds is null ? Noop.Instance :
            new Measurement(context, stage, aggregateSeconds);
    }

    public static async Task<T> MeasureAsync<T>(string stage, Func<Task<T>> operation)
    {
        using var measurement = Measure(stage);
        return await operation();
    }

    public static async Task MeasureAsync(string stage, Func<Task> operation)
    {
        using var measurement = Measure(stage);
        await operation();
    }

    public static void Mark(string stage, long? count = null)
    {
        if (Current.Value is { } context)
            Write(context, stage, 0, count);
    }

    private static void Write(Context context, string stage, double duration, long? count = null)
    {
        context.Capture?.Add(stage, duration, count);
        if (context.Log)
            context.Logger!.LogInformation(
                "LatencyProfile {TurnId} {Stage}: elapsed={ElapsedMilliseconds:F3}ms duration={DurationMilliseconds:F3}ms count={Count}",
                context.TurnId, stage, Stopwatch.GetElapsedTime(context.Started).TotalMilliseconds, duration, count);
    }

    // Bounded in-memory copy of the stage names for one turn, made when a client asks for detail.
    private sealed class Capture(long started)
    {
        private const int MaxStages = 64;
        private static readonly Regex StageName = new("^[a-z][a-z_.]{0,47}$", RegexOptions.CultureInvariant);
        private readonly object gate = new();
        private readonly List<Entry> entries = [];
        private readonly Dictionary<string, Entry> byName = new(StringComparer.Ordinal);

        private sealed class Entry(string name, int endMs)
        {
            public string Name { get; } = name;
            public int EndMs { get; } = endMs;
            public double TotalMs;
            public int N;
            public long? Count;
        }

        public void Add(string stage, double durationMs, long? count)
        {
            if (stage.StartsWith("stt.provider.", StringComparison.Ordinal)) return;
            if (stage.StartsWith("tool.", StringComparison.Ordinal)) stage = "tool";
            if (!StageName.IsMatch(stage)) return;
            lock (gate)
            {
                if (!byName.TryGetValue(stage, out var entry))
                {
                    if (entries.Count == MaxStages) return;
                    entry = new Entry(stage, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    entries.Add(entry);
                    byName.Add(stage, entry);
                }
                entry.TotalMs += durationMs;
                entry.N++;
                if (count is { } value) entry.Count = (entry.Count ?? 0) + value;
            }
        }

        public TurnLatencySnapshot Snapshot()
        {
            lock (gate)
            {
                return new TurnLatencySnapshot(entries
                    .Select(entry => new TurnLatencyStage(entry.Name, entry.EndMs, (int)Math.Round(entry.TotalMs), entry.N, entry.Count))
                    .ToArray());
            }
        }
    }

    private sealed class Measurement(Context? context, string stage, Histogram<double>? aggregateSeconds) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        public void Dispose()
        {
            var elapsed = Stopwatch.GetElapsedTime(started);
            aggregateSeconds?.Record(elapsed.TotalSeconds);
            if (context is not null) Write(context, stage, elapsed.TotalMilliseconds);
        }
    }

    private sealed class Scope(Context? previous, Context context) : IDisposable
    {
        public void Dispose()
        {
            Write(context, context.Component + ".exit", Stopwatch.GetElapsedTime(context.Started).TotalMilliseconds);
            Current.Value = previous;
        }
    }
}
