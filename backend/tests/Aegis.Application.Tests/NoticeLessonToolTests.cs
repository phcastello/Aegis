// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Sentinels;
using Aegis.Application.Tools;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class NoticeLessonToolTests
{
    private static readonly Guid Conversation = Guid.NewGuid();
    private static readonly Guid Message = Guid.NewGuid();

    [Fact]
    public async Task Save_suppresses_the_message_extraction_unless_it_carries_another_fact()
    {
        var lessons = new FakeLessons();
        var tool = new NoticeLessonSaveTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var context = new ToolExecutionContext(Conversation, Message, "isso é spam, não me avise mais disso");

        var alone = await tool.ExecuteAsync(Json("""{"text":"Não avisar sobre promoções de loja de inventário","hasOtherLastingFact":false}"""), context);
        var withFact = await tool.ExecuteAsync(Json("""{"text":"Avisos de prazo de matrícula são úteis","hasOtherLastingFact":true}"""), context);

        Assert.True(alone.Success);
        Assert.True(withFact.Success);
        Assert.Equal(2, lessons.Saved.Count);
        Assert.True(lessons.Saved[0].Suppress);
        Assert.False(lessons.Saved[1].Suppress);
        Assert.Equal(Message, lessons.Saved[0].Message);
        Assert.Equal(Conversation, lessons.Saved[0].Conversation);
    }

    [Fact]
    public async Task Save_refuses_a_secret_and_stores_nothing()
    {
        var lessons = new FakeLessons();
        var tool = new NoticeLessonSaveTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var context = new ToolExecutionContext(Conversation, Message, "guarde isso sobre avisos");

        var result = await tool.ExecuteAsync(Json("""{"text":"Avisar quando chegar o token ghp_abcdefghijklmnop123456","hasOtherLastingFact":false}"""), context);

        Assert.False(result.Success);
        Assert.Equal("memory_secret_not_allowed", result.ErrorCode);
        Assert.Empty(lessons.Saved);
    }

    [Fact]
    public async Task Save_rejects_text_over_the_stored_limit()
    {
        var lessons = new FakeLessons();
        var tool = new NoticeLessonSaveTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var context = new ToolExecutionContext(Conversation, Message, "x");
        var tooLong = new string('a', 501);

        var result = await tool.ExecuteAsync(Json($$"""{"text":"{{tooLong}}","hasOtherLastingFact":false}"""), context);

        Assert.False(result.Success);
        Assert.Equal("invalid_tool_arguments", result.ErrorCode);
        Assert.Empty(lessons.Saved);
    }

    [Fact]
    public async Task List_passes_the_source_filter_and_returns_only_active_lessons()
    {
        var lessons = new FakeLessons();
        var tool = new NoticeLessonSaveTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var list = new NoticeLessonListTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var context = new ToolExecutionContext(Conversation, Message, "x");
        await tool.ExecuteAsync(Json("""{"text":"Sem aviso de mercado","sourceKind":"github","hasOtherLastingFact":false}"""), context);
        await tool.ExecuteAsync(Json("""{"text":"Sem aviso de qualquer fonte","hasOtherLastingFact":false}"""), context);

        var result = await list.ExecuteAsync(Json("""{"sourceKind":"gmail"}"""), context);

        Assert.True(result.Success);
        Assert.Equal("gmail", lessons.ReadKind);
        Assert.Contains("Sem aviso de qualquer fonte", result.Content);
        Assert.DoesNotContain("Sem aviso de mercado", result.Content);
    }

    [Fact]
    public async Task Remove_deletes_a_known_lesson_and_reports_an_unknown_one()
    {
        var lessons = new FakeLessons();
        var tool = new NoticeLessonSaveTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var remove = new NoticeLessonRemoveTool(null!, new SentinelToolReferences(TimeProvider.System), lessons);
        var context = new ToolExecutionContext(Conversation, Message, "x");
        await tool.ExecuteAsync(Json("""{"text":"Sem aviso sobre cursos de férias","hasOtherLastingFact":false}"""), context);
        var id = lessons.Stored.Single().Id;

        var removed = await remove.ExecuteAsync(Json($$"""{"lessonId":"{{id}}"}"""), context);
        var again = await remove.ExecuteAsync(Json($$"""{"lessonId":"{{id}}"}"""), context);

        Assert.True(removed.Success);
        Assert.False(again.Success);
        Assert.Equal("notice_lesson_not_found", again.ErrorCode);
        Assert.Empty(lessons.Stored);
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private sealed class FakeLessons : INoticeLessons
    {
        public List<(string Text, string? Kind, Guid? Message, Guid? Conversation, bool Suppress)> Saved { get; } = [];
        public List<NoticeLesson> Stored { get; } = [];
        public string? ReadKind { get; private set; }

        public Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId, bool suppressExtraction, CancellationToken ct)
        {
            Saved.Add((text, sourceKind, sourceMessageId, sourceConversationId, suppressExtraction));
            var lesson = new NoticeLesson(Guid.NewGuid(), text, sourceKind, DateTimeOffset.UnixEpoch);
            Stored.Add(lesson);
            return Task.FromResult(lesson);
        }

        public Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct)
        {
            ReadKind = sourceKind;
            IReadOnlyList<NoticeLesson> visible = Stored.Where(x => sourceKind is null || x.SourceKind is null || x.SourceKind == sourceKind).ToList();
            return Task.FromResult(visible);
        }

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct) => Task.FromResult(Stored.RemoveAll(x => x.Id == id) > 0);
    }
}
