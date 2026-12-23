// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class HeldMemoryExtractionMigrationTests
{
    private const string BeforeHeld = "20261221120000_AddOwnerChatModel";

    // Disposable database only: the upgrade only widens the status check, so existing jobs keep their status.
    [NodePostgresTests.PostgresFact]
    public Task HeldStatusIsAllowedAfterTheMigration() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            await using var db = create();
            await db.GetService<IMigrator>().MigrateAsync();
            var definitions = await db.Database.SqlQueryRaw<string>(
                "SELECT pg_get_constraintdef(oid) AS \"Value\" FROM pg_constraint WHERE conname = 'CK_memory_extraction_status' AND conrelid = 'memory_extraction_jobs'::regclass")
                .ToListAsync();
            Assert.Contains("'Held'", Assert.Single(definitions));
        }, BeforeHeld);

    // A rollback must not turn speech that never had a positive sign into learnable Pending work.
    [NodePostgresTests.PostgresFact]
    public Task RollbackSuppressesHeldJobsInsteadOfReleasingThem() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            await using var db = create();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync();
            var conversation = new Conversation();
            var message = conversation.AddMessage("user", "Speech without a verdict.");
            db.Conversations.Add(conversation);
            db.MemoryExtractionJobs.Add(new MemoryExtractionJob(conversation.Id, message.Id, DateTimeOffset.UtcNow, held: true));
            await db.SaveChangesAsync();

            await migrator.MigrateAsync(BeforeHeld);
            var statuses = await db.Database.SqlQueryRaw<string>(
                "SELECT \"Status\" AS \"Value\" FROM memory_extraction_jobs").ToListAsync();
            Assert.Equal("Suppressed", Assert.Single(statuses));
        }, BeforeHeld);
}
