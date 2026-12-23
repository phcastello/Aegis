// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Invented stories only. The owner's path: memory_search, then memory_update or memory_forget, through the tools.
public sealed class MemoryClaimToolPathTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec10 = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec25 = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    private static MemoryClaimAttributes Stated() =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);

    private static MemorySearchTool SearchTool(MemoryService service, AegisDbContext db) =>
        new(service, new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System),
            new MemoryAutomaticOptions { ClaimsEnabled = true });

    private static MemoryService ServiceFor(AegisDbContext db, AegisMetrics metrics) =>
        new(new MemoryStore(db), TimeProvider.System, metrics, automatic: new MemoryAutomaticOptions { ClaimsEnabled = true },
            claimStore: new MemoryClaimStore(db));

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private static string FirstMemoryId(AegisToolResult result)
    {
        Assert.True(result.Success, result.Content);
        using var json = JsonDocument.Parse(result.Content);
        var memories = json.RootElement.GetProperty("memories").EnumerateArray().ToArray();
        Assert.NotEmpty(memories);
        return memories[0].GetProperty("memoryId").GetString()!;
    }

    [NodePostgresTests.PostgresFact]
    public Task MemoryForgetAfterSearchErasesEveryTextAndExcludesRepeatingMessages() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = new MemoryEntity("Dora", "pessoa", Dec1);
        var conversation = new Conversation();
        db.MemoryEntities.Add(dora);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var message = new ChatMessage(conversation.Id, ChatRoles.User, "Dora guarda um segredo de família", Dec1);
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync();
        var claim = new MemoryRecord("Dora guarda um segredo", null, null, Dec1, Stated());
        await store.CreateClaimAsync(claim, [new MemoryParticipant(claim.Id, dora.Id, "pessoa", "Dora", "Dora guarda um segredo",
            message.Id, MemoryParticipantLink.Resolved, Dec1)], Dec1, CancellationToken.None);
        using var metrics = new AegisMetrics();
        var service = ServiceFor(db, metrics);
        var context = new ToolExecutionContext(conversation.Id, message.Id, "O que a Dora guarda?");

        var found = await SearchTool(service, db).ExecuteAsync(Json(new { query = "Dora", about = "Dora" }), context);
        var forgotten = await new MemoryForgetTool(service).ExecuteAsync(Json(new { memoryId = FirstMemoryId(found) }), context);

        Assert.True(forgotten.Success, forgotten.Content);
        db.ChangeTracker.Clear();
        Assert.All(await db.MemoryRecords.Select(x => x.Content).ToListAsync(), content => Assert.Equal("", content));
        Assert.True(await db.MemoryContextExclusions.AnyAsync(x => x.MessageId == message.Id));
        Assert.True(await db.MemoryRestrictions.AnyAsync(x => x.Kind == MemoryRestrictionKind.ForgetLimit));
        var later = await SearchTool(service, db).ExecuteAsync(Json(new { query = "Dora", about = "Dora", knownAt = "2026-12-10T00:00:00Z" }), context);
        Assert.DoesNotContain("segredo", later.Content);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task MemoryUpdateAfterSearchRevisesTheClaimWithItsParticipants() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = new MemoryEntity("Dora", "pessoa", Dec1);
        var conversation = new Conversation();
        db.MemoryEntities.Add(dora);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var claim = new MemoryRecord("Dora toca violoncelo", null, Dec1.AddYears(5), Dec1, Stated());
        await store.CreateClaimAsync(claim, [new MemoryParticipant(claim.Id, dora.Id, "pessoa", "Dora", null, null,
            MemoryParticipantLink.Resolved, Dec1)], Dec1, CancellationToken.None);
        using var metrics = new AegisMetrics();
        var service = ServiceFor(db, metrics);
        var request = new ChatMessage(conversation.Id, ChatRoles.User, "Corrija a Dora");
        db.ChatMessages.Add(request);
        await db.SaveChangesAsync();
        var context = new ToolExecutionContext(conversation.Id, request.Id, "Corrija a Dora");

        var found = await SearchTool(service, db).ExecuteAsync(Json(new { query = "Dora", about = "Dora" }), context);
        var updated = await new MemoryUpdateTool(service).ExecuteAsync(Json(new { memoryId = FirstMemoryId(found), content = "Dora toca viola" }), context);

        Assert.True(updated.Success, updated.Content);
        db.ChangeTracker.Clear();
        var current = await db.MemoryRecords.Where(x => x.Status == MemoryStatus.Active).ToListAsync();
        var version = Assert.Single(current);
        Assert.Equal(claim.ValidUntil, version.ValidUntil);
        Assert.Equal("Dora toca viola", version.Content);
        Assert.Single(await db.MemoryParticipants.Where(p => p.ClaimId == version.Id).ToListAsync());
    }, null);
    [NodePostgresTests.PostgresFact]
    public Task MemoryForgetAfterAnUpdateErasesTheSupersededVersionToo() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = new MemoryEntity("Dora", "pessoa", Dec1);
        var conversation = new Conversation();
        db.MemoryEntities.Add(dora);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var claim = new MemoryRecord("Dora toca violoncelo", null, null, Dec1, Stated());
        await store.CreateClaimAsync(claim, [new MemoryParticipant(claim.Id, dora.Id, "pessoa", "Dora", null, null,
            MemoryParticipantLink.Resolved, Dec1)], Dec1, CancellationToken.None);
        using var metrics = new AegisMetrics();
        var service = ServiceFor(db, metrics);
        var request = new ChatMessage(conversation.Id, ChatRoles.User, "Dora");
        db.ChatMessages.Add(request);
        await db.SaveChangesAsync();
        var context = new ToolExecutionContext(conversation.Id, request.Id, "Dora");

        var first = await SearchTool(service, db).ExecuteAsync(Json(new { query = "Dora", about = "Dora" }), context);
        Assert.True((await new MemoryUpdateTool(service).ExecuteAsync(Json(new { memoryId = FirstMemoryId(first), content = "Dora toca viola" }), context)).Success);
        var second = await SearchTool(service, db).ExecuteAsync(Json(new { query = "Dora", about = "Dora" }), context);
        var forgotten = await new MemoryForgetTool(service).ExecuteAsync(Json(new { memoryId = FirstMemoryId(second) }), context);

        Assert.True(forgotten.Success, forgotten.Content);
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.MemoryRecords.CountAsync());
        Assert.All(await db.MemoryRecords.Select(x => x.Content).ToListAsync(), content => Assert.Equal("", content));
        var past = await SearchTool(service, db).ExecuteAsync(Json(new { query = "Dora", about = "Dora", knownAt = "2026-12-10T00:00:00Z" }), context);
        Assert.DoesNotContain("violoncelo", past.Content);
    }, null);
}
