// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Chat;
using Aegis.Application.Turns;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ChatMessageEditPostgresTests
{
    [NodePostgresTests.PostgresFact]
    public Task ConcurrentEditsOfTheSameMessageLeaveOneValidConversation() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            Guid conversationId;
            Guid firstId;
            await using (var seed = create())
            {
                var conversation = new Conversation("Teste");
                seed.Conversations.Add(conversation);
                var first = new ChatMessage(conversation.Id, "user", "U1", DateTimeOffset.UtcNow.AddMinutes(-3));
                var reply = new ChatMessage(conversation.Id, "assistant", "A1", DateTimeOffset.UtcNow.AddMinutes(-2));
                var last = new ChatMessage(conversation.Id, "user", "U2", DateTimeOffset.UtcNow.AddMinutes(-1));
                seed.ChatMessages.AddRange(first, reply, last);
                await seed.SaveChangesAsync();
                conversationId = conversation.Id;
                firstId = last.Id;
            }

            var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(async i =>
            {
                await using var db = create();
                await using var harness = ChatEditHarness.Create(db);
                try
                {
                    await harness.Chat.SendMessageAsync(harness.Edit(conversationId, firstId, "NOVA-" + i));
                    return "accepted";
                }
                catch (ArgumentException exception) when (exception.ParamName == nameof(SendMessageRequest.ReplaceMessageId))
                {
                    return "refused";
                }
            }));

            Assert.Equal(1, attempts.Count(a => a == "accepted"));
            Assert.Equal(1, attempts.Count(a => a == "refused"));
            await using var check = create();
            var visible = await check.ChatMessages.Where(m => m.ConversationId == conversationId)
                .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync();
            Assert.Equal(4, visible.Count);
            Assert.Equal("user", visible[2].Role);
            Assert.StartsWith("NOVA-", visible[2].Content);
            Assert.Equal(1, await check.ChatMessages.IgnoreQueryFilters().CountAsync(m => m.ConversationId == conversationId && m.SupersededAt != null));
        });

    [NodePostgresTests.PostgresFact]
    public Task EditHidesLaterMessagesMovesFilesCancelsPendingWorkAndRollsBackWhenNotCommitted() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var conversation = new Conversation("Teste");
            var first = new ChatMessage(conversation.Id, "user", "U1", now);
            var reply = new ChatMessage(conversation.Id, "assistant", "A1", now.AddMinutes(1));
            var edited = new ChatMessage(conversation.Id, "user", "U2", now.AddMinutes(2));
            var later = new ChatMessage(conversation.Id, "assistant", "A2", now.AddMinutes(3));
            var pendingJob = new MemoryExtractionJob(conversation.Id, edited.Id, now);
            var heldJob = new MemoryExtractionJob(conversation.Id, later.Id, now, held: true);
            var keptJob = new MemoryExtractionJob(conversation.Id, first.Id, now);
            var research = new ResearchJob(Guid.NewGuid(), conversation.Id, edited.Id, now);
            await using (var seed = create())
            {
                seed.Conversations.Add(conversation);
                seed.ChatMessages.AddRange(first, reply, edited, later);
                await seed.SaveChangesAsync();
                seed.MemoryExtractionJobs.AddRange(pendingJob, heldJob, keptJob);
                seed.ResearchJobs.Add(research);
                seed.ChatAttachments.Add(new ChatAttachment(edited.Id, 0, "nota.txt", "text/plain", "anexo"u8.ToArray()));
                await seed.SaveChangesAsync();
            }

            var replacement = new ChatMessage(conversation.Id, "user", "NOVA-2", now.AddMinutes(4));
            await using (var rolledBack = create())
            {
                await using var scope = await rolledBack.BeginMessageEditAsync(edited, replacement.Id, 1, now.AddMinutes(4));
            }

            await using (var edit = create())
            {
                await using var scope = await edit.BeginMessageEditAsync(edited, replacement.Id, 1, now.AddMinutes(4));
                edit.ChatMessages.Add(replacement);
                await edit.SaveChangesAsync();
                await scope.CommitAsync();
            }

            await using var check = create();
            var visible = await check.ChatMessages.Where(m => m.ConversationId == conversation.Id)
                .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Select(m => m.Id).ToListAsync();
            Assert.Equal(new[] { first.Id, reply.Id, replacement.Id }, visible);
            Assert.NotNull(await check.ChatMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == edited.Id && m.SupersededAt != null));
            Assert.NotNull(await check.ChatMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == later.Id && m.SupersededAt != null));
            var moved = await check.ChatAttachments.SingleAsync();
            Assert.Equal(replacement.Id, moved.MessageId);
            Assert.Equal(1, moved.Position);
            Assert.Equal(MemoryExtractionStatus.Suppressed, (await check.MemoryExtractionJobs.SingleAsync(j => j.Id == pendingJob.Id)).Status);
            Assert.Equal(MemoryExtractionStatus.Suppressed, (await check.MemoryExtractionJobs.SingleAsync(j => j.Id == heldJob.Id)).Status);
            Assert.Equal(MemoryExtractionStatus.Pending, (await check.MemoryExtractionJobs.SingleAsync(j => j.Id == keptJob.Id)).Status);
            Assert.Equal(ResearchJob.Cancelled, (await check.ResearchJobs.SingleAsync(j => j.Id == research.Id)).State);
            Assert.NotNull(await check.GetChatMessageIncludingSupersededAsync(edited.Id));
            Assert.Null(await check.GetChatMessageAsync(edited.Id));
            Assert.Equal(3, (await check.GetRecentConversationSummariesAsync(10)).Single().MessageCount);
        });

    [NodePostgresTests.PostgresFact]
    public Task EditRetiresObservedResultsBeatsAFinishingWorkerAndHidesALateSave() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var conversation = new Conversation("Teste");
            var first = new ChatMessage(conversation.Id, "user", "U1", now);
            var edited = new ChatMessage(conversation.Id, "user", "U2", now.AddMinutes(2));
            var research = new ResearchJob(Guid.NewGuid(), conversation.Id, edited.Id, now);
            var before = new ToolContextEntry(conversation.Id, "memory", "memory_reference", "a", "{}", "t", now.AddDays(1), now.AddMinutes(1));
            var observed = new ToolContextEntry(conversation.Id, "memory", "memory_reference", "b", "{}", "t", now.AddDays(1), now.AddMinutes(3));
            await using (var seed = create())
            {
                seed.Conversations.Add(conversation);
                seed.ChatMessages.AddRange(first, edited);
                await seed.SaveChangesAsync();
                seed.ResearchJobs.Add(research);
                seed.ToolContextEntries.AddRange(before, observed);
                await seed.SaveChangesAsync();
            }

            // A worker loaded the job before the edit and finishes at the same moment.
            await using var worker = create();
            var running = await worker.ResearchJobs.SingleAsync();
            running.Fail("late", now);
            await using (var edit = create())
            {
                await using var scope = await edit.BeginMessageEditAsync(edited, Guid.NewGuid(), 0, now.AddMinutes(4));
                await scope.CommitAsync();
            }
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => worker.SaveChangesAsync());

            await using (var late = create())
            {
                var answer = new ChatMessage(conversation.Id, "assistant", "antiga", now.AddMinutes(3));
                late.ChatMessages.Add(answer);
                late.LlmRequestAudits.Add(new LlmRequestAudit(conversation.Id, edited.Id, answer.Id, "t", "t", true, 1, "{}", 200, null, null, null));
                late.ResearchJobs.Add(new ResearchJob(Guid.NewGuid(), conversation.Id, edited.Id, now));
                await late.SaveChangesAsync();
            }

            await using var check = create();
            Assert.Equal(["antiga"], (await check.ChatMessages.IgnoreQueryFilters().Where(m => m.Role == "assistant").Select(m => m.Content).ToListAsync()));
            Assert.Empty(await check.ChatMessages.Where(m => m.Role == "assistant").ToListAsync());
            Assert.All(await check.ResearchJobs.ToListAsync(), j => Assert.Equal(ResearchJob.Cancelled, j.State));
            Assert.Equal([before.Id], await check.ToolContextEntries.Where(e => e.ReplacedAt == null).Select(e => e.Id).ToListAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task AMessageCanBeEditedThreeTimesInARow() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var conversation = new Conversation("Teste");
            var current = new ChatMessage(conversation.Id, "user", "U1", now);
            await using (var seed = create())
            {
                seed.Conversations.Add(conversation);
                seed.ChatMessages.AddRange(current, new ChatMessage(conversation.Id, "assistant", "A1", now.AddSeconds(1)));
                await seed.SaveChangesAsync();
            }

            for (var round = 0; round < 3; round++)
            {
                var at = now.AddMinutes(10 * (round + 1));
                var replacement = new ChatMessage(conversation.Id, "user", $"NOVA-{round}", at);
                await using (var edit = create())
                {
                    var target = await edit.ChatMessages.SingleAsync(m => m.Id == current.Id);
                    await using var scope = await edit.BeginMessageEditAsync(target, replacement.Id, 0, at);
                    edit.ChatMessages.Add(replacement);
                    await edit.SaveChangesAsync();
                    await scope.CommitAsync();
                }
                await using (var work = create())
                {
                    work.ChatMessages.Add(new ChatMessage(conversation.Id, "assistant", $"RESP-{round}", at.AddSeconds(69)));
                    await work.SaveChangesAsync();
                }
                current = replacement;
                await using var check = create();
                var visible = await check.ChatMessages.Where(m => m.ConversationId == conversation.Id)
                    .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Select(m => m.Content).ToListAsync();
                Assert.Equal([$"NOVA-{round}", $"RESP-{round}"], visible);
            }
        });

    [NodePostgresTests.PostgresFact]
    public Task UncommittedEditHidesNothing() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var conversation = new Conversation("Teste");
            var first = new ChatMessage(conversation.Id, "user", "U1", now);
            var last = new ChatMessage(conversation.Id, "user", "U2", now.AddMinutes(1));
            await using (var seed = create())
            {
                seed.Conversations.Add(conversation);
                seed.ChatMessages.AddRange(first, last);
                await seed.SaveChangesAsync();
            }

            await using (var db = create())
            {
                await using var scope = await db.BeginMessageEditAsync(last, Guid.NewGuid(), 0, now.AddMinutes(2));
                // Nothing is visible as superseded until the edit commits; this scope is never committed.
                await using var other = create();
                Assert.Equal(2, await other.ChatMessages.CountAsync(m => m.ConversationId == conversation.Id));
            }

            await using var check = create();
            Assert.Equal(2, await check.ChatMessages.CountAsync(m => m.ConversationId == conversation.Id));
            Assert.Equal(2, (await check.GetRecentConversationSummariesAsync(10)).Single().MessageCount);
        });

    // The old turn saves after the edit committed: its tool results, memory job and answer must not become visible.
    [NodePostgresTests.PostgresFact]
    public Task OldTurnSavingAfterTheEditLeavesNothingVisible() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var conversation = new Conversation("Teste");
            var first = new ChatMessage(conversation.Id, "user", "U1", now);
            var old = new ChatMessage(conversation.Id, "user", "U2", now.AddMinutes(2));
            var running = new MemoryExtractionJob(conversation.Id, old.Id, now);
            await using (var seed = create())
            {
                seed.Conversations.Add(conversation);
                seed.ChatMessages.AddRange(first, old);
                await seed.SaveChangesAsync();
                seed.MemoryExtractionJobs.Add(running);
                await seed.SaveChangesAsync();
                // The memory worker claimed the job of the message that is about to be replaced.
                await seed.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE memory_extraction_jobs SET \"Status\" = 'Processing', \"LeaseId\" = {Guid.NewGuid()}, \"LeaseExpiresAt\" = {now.AddHours(1)} WHERE \"Id\" = {running.Id}");
            }

            await using (var edit = create())
            {
                await using var scope = await edit.BeginMessageEditAsync(old, Guid.NewGuid(), 0, now.AddMinutes(4));
                await scope.CommitAsync();
            }

            await using (var late = create())
            {
                late.TurnUserMessageId = old.Id;
                var answer = new ChatMessage(conversation.Id, "assistant", "antiga", now.AddMinutes(5));
                late.ChatMessages.Add(answer);
                late.LlmRequestAudits.Add(new LlmRequestAudit(conversation.Id, old.Id, answer.Id, "t", "t", true, 1, "{}", 200, null, null, null));
                late.ToolContextEntries.Add(new ToolContextEntry(conversation.Id, "memory", "memory_reference", "late", "{}", "t", now.AddDays(1), now.AddMinutes(5)));
                await late.SaveChangesAsync();
            }

            await using var check = create();
            Assert.Empty(await check.ChatMessages.Where(m => m.Role == "assistant").ToListAsync());
            Assert.Empty(await check.ToolContextEntries.Where(e => e.ReplacedAt == null).ToListAsync());
            Assert.All(await check.MemoryExtractionJobs.ToListAsync(), j => Assert.Equal(MemoryExtractionStatus.Suppressed, j.Status));
            Assert.Null((await check.MemoryExtractionJobs.SingleAsync(j => j.Id == running.Id)).LeaseId);
        });

    // The old turn finishes at the same moment: its save lands while the edit is still open and must wait for it.
    [NodePostgresTests.PostgresFact]
    public Task OldTurnFinishingWhileTheEditIsOpenIsHiddenWhenItCommits() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var conversation = new Conversation("Teste");
            var first = new ChatMessage(conversation.Id, "user", "U1", now);
            var old = new ChatMessage(conversation.Id, "user", "U2", now.AddMinutes(2));
            await using (var seed = create())
            {
                seed.Conversations.Add(conversation);
                seed.ChatMessages.AddRange(first, old);
                await seed.SaveChangesAsync();
            }

            await using var edit = create();
            var replacement = new ChatMessage(conversation.Id, "user", "NOVA", now.AddMinutes(4));
            await using var scope = await edit.BeginMessageEditAsync(old, replacement.Id, 0, now.AddMinutes(4));
            await using var late = create();
            late.TurnUserMessageId = old.Id;
            var answer = new ChatMessage(conversation.Id, "assistant", "antiga", now.AddMinutes(5));
            late.ChatMessages.Add(answer);
            late.LlmRequestAudits.Add(new LlmRequestAudit(conversation.Id, old.Id, answer.Id, "t", "t", true, 1, "{}", 200, null, null, null));
            late.ToolContextEntries.Add(new ToolContextEntry(conversation.Id, "memory", "memory_reference", "late", "{}", "t", now.AddDays(1), now.AddMinutes(5)));
            var saving = late.SaveChangesAsync();
            await Task.Delay(500);
            Assert.False(saving.IsCompleted);
            edit.ChatMessages.Add(replacement);
            await edit.SaveChangesAsync();
            await scope.CommitAsync();
            await saving.WaitAsync(TimeSpan.FromSeconds(10));

            await using var check = create();
            Assert.Equal(["NOVA", "U1"], (await check.ChatMessages.Select(m => m.Content).ToListAsync()).Order().ToArray());
            Assert.Empty(await check.ToolContextEntries.Where(e => e.ReplacedAt == null).ToListAsync());
        });
}
