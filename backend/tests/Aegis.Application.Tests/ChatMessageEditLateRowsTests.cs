// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// What an edit must hide beyond the messages: observed results, work in flight and answers that are saved late.
public sealed class ChatMessageEditLateRowsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");

    private static LlmRequestAudit Audit(Guid conversation, Guid user, Guid answer) =>
        new(conversation, user, answer, "test", "test", true, 1, "{}", 200, null, null, null);

    private static ToolContextEntry Entry(Guid conversation, string scope, string type, DateTimeOffset at) =>
        new(conversation, scope, type, Guid.NewGuid().ToString("N"), "{}", "test", Now.AddDays(1), at);

    private static async Task<(Guid Conversation, ChatMessage Old, ChatMessage Edited)> SeedAsync(AegisDbContext db)
    {
        var conversation = new Conversation("Teste");
        var old = new ChatMessage(conversation.Id, "user", "U1", Now);
        var edited = new ChatMessage(conversation.Id, "user", "U2", Now.AddMinutes(2));
        db.Conversations.Add(conversation);
        db.ChatMessages.AddRange(old, new ChatMessage(conversation.Id, "assistant", "A1", Now.AddMinutes(1)), edited);
        await db.SaveChangesAsync();
        return (conversation.Id, old, edited);
    }

    [Fact]
    public async Task EditRetiresWhatTheHiddenTurnsObservedAndKeepsEarlierResults()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversation, _, edited) = await SeedAsync(h.Db);
        var before = Entry(conversation, "memory", "memory_reference", Now.AddMinutes(1));
        var memory = Entry(conversation, "memory", "memory_reference", Now.AddMinutes(3));
        var reminders = Entry(conversation, "reminder", "reminder_list", Now.AddMinutes(3));
        h.Db.ToolContextEntries.AddRange(before, memory, reminders);
        await h.Db.SaveChangesAsync();

        await using (var scope = await h.Db.BeginMessageEditAsync(edited, Guid.NewGuid(), 0, Now.AddMinutes(4)))
            await scope.CommitAsync();

        var kept = await h.Db.ToolContextEntries.Where(e => e.ReplacedAt == null).Select(e => e.Id).ToListAsync();
        Assert.Equal([before.Id], kept);
    }

    [Fact]
    public async Task AnswerSavedAfterTheEditStaysHiddenAndItsResearchIsCancelled()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversation, _, edited) = await SeedAsync(h.Db);
        await using (var scope = await h.Db.BeginMessageEditAsync(edited, Guid.NewGuid(), 0, Now.AddMinutes(4)))
            await scope.CommitAsync();

        // The old turn finishes its save only now.
        var late = new ChatMessage(conversation, "assistant", "resposta antiga", Now.AddMinutes(3));
        h.Db.ChatMessages.Add(late);
        h.Db.LlmRequestAudits.Add(Audit(conversation, edited.Id, late.Id));
        h.Db.ResearchJobs.Add(new ResearchJob(Guid.NewGuid(), conversation, edited.Id, Now));
        await h.Db.SaveChangesAsync();

        Assert.DoesNotContain(await h.VisibleAsync(conversation), m => m.Id == late.Id);
        Assert.Equal(ResearchJob.Cancelled, (await h.Db.ResearchJobs.SingleAsync()).State);
    }

    [Fact]
    public async Task AnswerOfAVisibleTurnIsNotHidden()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversation, _, edited) = await SeedAsync(h.Db);
        var answer = new ChatMessage(conversation, "assistant", "resposta", Now.AddMinutes(3));
        h.Db.ChatMessages.Add(answer);
        h.Db.LlmRequestAudits.Add(Audit(conversation, edited.Id, answer.Id));
        await h.Db.SaveChangesAsync();

        Assert.Contains(await h.VisibleAsync(conversation), m => m.Id == answer.Id);
    }

    [Fact]
    public async Task FeedbackGivenOnAnAnswerLaterEditedAwayStaysInTheList()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversation, old, _) = await SeedAsync(h.Db);
        var answer = await h.Db.ChatMessages.SingleAsync(m => m.Role == "assistant");
        var feedback = new MessageFeedback(conversation, answer.Id, "bad", null, "errou");
        h.Db.MessageFeedback.Add(feedback);
        await h.Db.SaveChangesAsync();

        await using (var scope = await h.Db.BeginMessageEditAsync(old, Guid.NewGuid(), 0, Now.AddMinutes(4)))
            await scope.CommitAsync();

        Assert.Equal(feedback.Id, Assert.Single(await h.Db.GetRecentMessageFeedbackAsync(10)).Id);
        Assert.NotNull(await h.Db.GetMessageFeedbackWithMessageAsync(feedback.Id));
    }
}
