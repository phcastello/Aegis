// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class OwnerChatModelMigrationTests
{
    private const string BeforeChatModel = "20261218032019_AddSentinelTaskNoticeLimit";

    // Disposable database only: the upgrade adds two nullable columns and keeps existing rows.
    [NodePostgresTests.PostgresFact]
    public Task ChatModelMigrationAddsTwoNullableColumns() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            await using var db = create();
            await db.GetService<IMigrator>().MigrateAsync();
            var columns = await db.Database.SqlQueryRaw<string>(
                "SELECT column_name || ':' || is_nullable || ':' || character_maximum_length AS \"Value\" FROM information_schema.columns " +
                "WHERE table_schema = current_schema() AND table_name = 'owner_preferences' AND column_name IN ('ChatModel', 'ChatReasoningEffort') ORDER BY column_name")
                .ToListAsync();
            Assert.Equal(["ChatModel:YES:64", "ChatReasoningEffort:YES:16"], columns);
        }, BeforeChatModel);

    // The hand-written Designer and snapshot must match the model, or the next generated migration would carry a diff.
    [Fact]
    public void SnapshotMatchesTheModel()
    {
        using var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        Assert.Empty(differences);
    }
}
