// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class NoticeLessonsInDecisionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private const string GmailLesson = "Avisos de assinatura de Quintília não me interessam.";
    private const string GitHubLesson = "Menções em repositórios antigos podem ser ignoradas.";
    private const string GeneralLesson = "Avisos sobre taxas de feira valem a pena.";

    [Fact]
    public async Task LessonsOfTheSourceAndTheGeneralOnesReachTheDecisionAsData()
    {
        var lessons = new FakeLessons(
            new NoticeLesson(Guid.NewGuid(), GmailLesson, "gmail", Now),
            new NoticeLesson(Guid.NewGuid(), GitHubLesson, "github", Now),
            new NoticeLesson(Guid.NewGuid(), GeneralLesson, null, Now));
        var model = new RecordingModel("""{"outcome":"silent","reason":"not_relevant"}""");
        var evaluator = new SentinelEvaluator(model, null, lessons);

        await evaluator.AssessGeneralAsync(Mail(), [], Now, default, sourceKind: "gmail");

        Assert.Equal("gmail", lessons.LastSourceKind);
        var evidence = JsonDocument.Parse(model.Request!.Request.InputItems![1].GetProperty("content").GetString()!);
        var texts = evidence.RootElement.GetProperty("noticeLessons").EnumerateArray()
            .Select(x => x.GetProperty("text").GetString()).ToArray();
        Assert.Contains(GmailLesson, texts);
        Assert.Contains(GeneralLesson, texts);
        Assert.DoesNotContain(GitHubLesson, texts);
        var policy = model.Request!.Request.InputItems![0].GetProperty("content").GetString()!;
        Assert.Contains("noticeLessons", policy);
    }

    [Fact]
    public async Task AFailureToReadTheLessonsDoesNotBlockTheDecision()
    {
        var model = new RecordingModel("""{"outcome":"silent","reason":"not_relevant"}""");
        var evaluator = new SentinelEvaluator(model, null, new FailingLessons());

        var decision = await evaluator.AssessGeneralAsync(Mail(), [], Now, default, sourceKind: "gmail");

        Assert.Equal("silent", decision.Outcome);
        Assert.Equal("not_relevant", decision.Reason);
        Assert.NotNull(model.Request);
    }

    [Fact]
    public async Task CalendarDecisionReadsOnlyTheCommonMemoryPartOfThePersonalContext()
    {
        var context = new RecordingContext(new SentinelContextItem("common_memory", "Memória de teste sobre Odete."));
        var model = new RecordingModel("""{"outcome":"silent","reason":"not_relevant"}""");
        var evaluator = new SentinelEvaluator(model, context, new FakeLessons());

        await evaluator.AssessCalendarAsync(Mail(), [], Now, default, sourceKind: "google_calendar");

        Assert.True(context.LastMemoryOnly);
        var evidence = JsonDocument.Parse(model.Request!.Request.InputItems![1].GetProperty("content").GetString()!);
        var item = Assert.Single(evidence.RootElement.GetProperty("personalContext").EnumerateArray());
        Assert.Equal("common_memory", item.GetProperty("source").GetString());
        var audit = JsonSerializer.Serialize(model.Request.Request.AuditInputItems);
        Assert.DoesNotContain("Odete", audit);
    }

    [Fact]
    public async Task GeneralDecisionStillReadsTheFullPersonalContext()
    {
        var context = new RecordingContext(new SentinelContextItem("recent_user_statement", "Frase de teste."));
        var model = new RecordingModel("""{"outcome":"silent","reason":"not_relevant"}""");
        var evaluator = new SentinelEvaluator(model, context, new FakeLessons());

        await evaluator.AssessGeneralAsync(Mail(), [], Now, default, sourceKind: "gmail");

        Assert.False(context.LastMemoryOnly);
    }

    [Fact]
    public async Task AFailureToReadTheMemoryDoesNotBlockTheDecision()
    {
        var model = new RecordingModel("""{"outcome":"silent","reason":"not_relevant"}""");
        var evaluator = new SentinelEvaluator(model, new FailingContext(), new FakeLessons());

        var decision = await evaluator.AssessCalendarAsync(Mail(), [], Now, default, sourceKind: "google_calendar");

        Assert.Equal("silent", decision.Outcome);
        Assert.NotNull(model.Request);
    }

    private static SentinelObservation Mail() =>
        new("gmail:invented", "thread-invented", Now, "Aviso de teste", "Remetente Inventado", "Corpo de teste sobre Odete.",
            false, "https://mail.google.com/mail/#all/invented");

    private sealed class FakeLessons(params NoticeLesson[] items) : INoticeLessons
    {
        public string? LastSourceKind { get; private set; }

        public Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId,
            bool suppressExtraction, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct)
        {
            LastSourceKind = sourceKind;
            // Same rule as the store: a lesson without a source applies to every source.
            IReadOnlyList<NoticeLesson> rows = items.Where(x => sourceKind is null || x.SourceKind is null || x.SourceKind == sourceKind).ToArray();
            return Task.FromResult(rows);
        }

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FailingLessons : INoticeLessons
    {
        public Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId,
            bool suppressExtraction, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct) =>
            throw new InvalidOperationException("Leitura de teste indisponível.");

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FailingContext : ISentinelPersonalContext
    {
        public Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now,
            CancellationToken ct, bool memoryOnly = false) => throw new InvalidOperationException("Memória de teste indisponível.");
    }

    private sealed class RecordingContext(params SentinelContextItem[] items) : ISentinelPersonalContext
    {
        public bool LastMemoryOnly { get; private set; }

        public Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now,
            CancellationToken ct, bool memoryOnly = false)
        {
            LastMemoryOnly = memoryOnly;
            return Task.FromResult<IReadOnlyList<SentinelContextItem>>(items);
        }
    }

    private sealed class RecordingModel(string response) : IAegisModelClient
    {
        public ModelToolRequest? Request { get; private set; }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ModelToolResponse(response, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
