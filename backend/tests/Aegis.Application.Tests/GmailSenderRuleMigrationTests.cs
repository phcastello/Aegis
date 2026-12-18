// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class GmailSenderRuleMigrationTests
{
    private const string BeforeSenderRules = "20261208134651_AddGmailSentinelDigest";

    // Disposable database only: the migration is applied on top of the previous schema, as in an upgrade.
    [NodePostgresTests.PostgresFact]
    public Task SenderRuleMigrationIsAdditiveAndEnforcesOneRulePerAddress() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            await using var db = create();
            await db.GetService<IMigrator>().MigrateAsync();

            await db.Database.ExecuteSqlRawAsync("UPDATE sentinel_decisions SET \"SenderAddress\" = NULL WHERE false");
            await db.Database.ExecuteSqlRawAsync("UPDATE pending_email_actions SET \"SenderAddress\" = NULL WHERE false");
            const string insert = "INSERT INTO gmail_sender_rules (\"Id\", \"SenderAddress\", \"Mode\", \"CreatedAt\", \"UpdatedAt\") " +
                "VALUES (gen_random_uuid(), 'remetente@exemplo.test', 'mute', now(), now())";
            await db.Database.ExecuteSqlRawAsync(insert);
            await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(insert));
        }, BeforeSenderRules);
}
