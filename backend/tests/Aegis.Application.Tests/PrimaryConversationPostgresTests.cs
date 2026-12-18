// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class PrimaryConversationPostgresTests
{
    [NodePostgresTests.PostgresFact]
    public Task ResolvesLegacyGmailConversationByIdAndPreservesItsHistoryOnUpgrade() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var existingId = Guid.NewGuid();
            var unrelatedId = Guid.NewGuid();
            var messageId = Guid.NewGuid();
            var sentinelId = Guid.NewGuid();
            var date = DateTimeOffset.Parse("2026-11-30T15:00:00Z");
            await using (var legacy = create())
            {
                await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO conversations ("Id", "Title", "TitleSource", "LastProactiveSequence", "CreatedAt", "UpdatedAt")
                    VALUES ({existingId}, 'Outro título', 'default', 1, {date}, {date}),
                        ({unrelatedId}, 'Acompanhamento geral do Gmail', 'default', 0, {date}, {date});
                    INSERT INTO chat_messages ("Id", "ConversationId", "Role", "Content", "IsProactive", "ProactiveSequence", "CreatedAt", "UpdatedAt")
                    VALUES ({messageId}, {existingId}, 'assistant', 'Seu prazo mudou.', TRUE, 1, {date}, {date});
                    INSERT INTO sentinels ("Id", "ConversationId", "Objective", "IntervalMinutes", "Status", "CreatedAt", "UpdatedAt", "NextRunAt", "Revision", "IsGeneral")
                    VALUES ({sentinelId}, {existingId}, 'Gmail', 5, 'general_active', {date}, {date}, {date}, 0, TRUE);
                    """);
                await legacy.Database.MigrateAsync();
            }

            var destinations = await Task.WhenAll(ResolveAsync(create), ResolveAsync(create), ResolveAsync(create));
            Assert.All(destinations, id => Assert.Equal(existingId, id));
            await using var db = create();
            var primary = await db.Conversations.SingleAsync(c => c.IsPrimary);
            Assert.Equal(existingId, primary.Id);
            Assert.Equal("Aegis", primary.Title);
            Assert.Equal(1, primary.LastProactiveSequence);
            Assert.Equal(existingId, (await db.ChatMessages.SingleAsync(m => m.Id == messageId)).ConversationId);
            Assert.Equal(2, await db.Conversations.CountAsync());
            Assert.Equal(sentinelId, (await db.Sentinels.SingleAsync()).Id);
        }, "20261130172505_AddGeneralGmailSentinel");

    [NodePostgresTests.PostgresFact]
    public Task ConcurrentColdStartsCreateOnePrimaryAndDeletedConversationKeepsItsHistory() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var destinations = await Task.WhenAll(ResolveAsync(create), ResolveAsync(create), ResolveAsync(create));
            Assert.All(destinations, id => Assert.Equal(destinations[0], id));
            await using (var db = create())
            {
                var original = await db.Conversations.SingleAsync();
                Assert.True(original.IsPrimary);
                Assert.Equal(destinations[0], original.Id);
                db.ChatMessages.Add(original.AddProactiveMessage("Aviso anterior", DateTimeOffset.UtcNow));
                original.Delete();
                await db.SaveChangesAsync();
            }

            var replacement = await ResolveAsync(create);
            Assert.NotEqual(destinations[0], replacement);
            await using var reloaded = create();
            Assert.Equal(replacement, (await reloaded.Conversations.SingleAsync(c => c.IsPrimary && c.DeletedAt == null)).Id);
            Assert.Equal(destinations[0], (await reloaded.ChatMessages.SingleAsync()).ConversationId);
        });

    private static async Task<Guid> ResolveAsync(Func<AegisDbContext> create)
    {
        await using var db = create();
        return await new PrimaryConversationService(db, new ReminderInterventionStore(db, TimeProvider.System))
            .GetOrCreateAsync(default);
    }
}
