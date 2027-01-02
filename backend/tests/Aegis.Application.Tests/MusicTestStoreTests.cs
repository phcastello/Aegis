// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Api.Nodes;
using Aegis.Application.Nodes;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class MusicTestStoreTests : IDisposable
{
    private readonly AegisDbContext db = new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Guid node = Guid.NewGuid(), id = Guid.NewGuid();

    private MusicTestStore Store() => new(db);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
    private const string Good = """{"schemaVersion":1,"status":"finished","ways":[{"way":"mic","musicAloneDb":-24.3,"calls":[{"distance":1,"wouldWake":true}]}]}""";

    [Fact]
    public async Task NumbersAreKeptForTheNodeAndTheSameResultCanBeSentAgain()
    {
        await Store().SaveAsync(node, id, Json(Good), default);
        await Store().SaveAsync(node, id, Json(Good), default);
        var kept = Assert.Single(db.NodeMusicTests.AsNoTracking());
        Assert.Equal((node, id, Good), (kept.NodeId, kept.Id, kept.Result));
    }

    [Fact]
    public async Task AnotherBodyUnderTheSameIdentifierIsAConflict()
    {
        await Store().SaveAsync(node, id, Json(Good), default);
        var error = await Assert.ThrowsAsync<NodeException>(() => Store().SaveAsync(node, id, Json(Good.Replace("-24.3", "-20")), default));
        Assert.Equal(409, error.Status);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":1.5}""")]
    [InlineData("""{"schemaVersion":99999999999}""")]
    [InlineData("""{"status":"finished"}""")]
    [InlineData("""{"schemaVersion":1,"note":"this text is much too long to be a short code at all"}""")]
    [InlineData("""{"schemaVersion":1,"a_key_that_is_far_too_long_to_be_a_short_code_name":1}""")]
    public async Task OnlyNumbersAndShortCodesAreAccepted(string body)
    {
        await Assert.ThrowsAsync<NodeException>(() => Store().SaveAsync(node, id, Json(body), default));
        Assert.Empty(db.NodeMusicTests);
    }

    [Fact]
    public async Task AnOversizedBodyIsRefused()
    {
        var big = "{\"schemaVersion\":1,\"x\":[" + string.Join(",", Enumerable.Repeat("1234567.5", MusicTestStore.MaximumBytes / 6)) + "]}";
        await Assert.ThrowsAsync<NodeException>(() => Store().SaveAsync(node, id, Json(big), default));
    }

    // Disposable database only: the table is added on top of the previous schema, as in an upgrade.
    [NodePostgresTests.PostgresFact]
    public Task TheNumbersSurviveInPostgresAfterTheUpgrade() => NodePostgresTests.WithDatabase(async create =>
    {
        await using (var first = create())
        {
            await first.GetService<IMigrator>().MigrateAsync();
            Assert.False(first.Database.HasPendingModelChanges());
            await new MusicTestStore(first).SaveAsync(node, id, Json(Good), default);
        }
        await using var second = create();
        await new MusicTestStore(second).SaveAsync(node, id, Json(Good), default);
        Assert.Equal(Good, Assert.Single(await second.NodeMusicTests.ToListAsync()).Result);
    }, "20261226180000_AddChatAttachmentImageInfo");

    public void Dispose() => db.Dispose();
}
