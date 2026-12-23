// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Aegis.Application.Tests;

// The controller through a TestServer: route, cache header, camelCase names and nulls kept. Invented data only.
public sealed class MemoryMapApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    [Fact]
    public async Task Map_route_answers_no_store_camel_case_json_and_keeps_nulls()
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        var database = Guid.NewGuid().ToString();
        builder.Services.AddControllers().AddApplicationPart(typeof(MemoryMapController).Assembly);
        builder.Services.AddDbContext<AegisDbContext>(o => o.UseInMemoryDatabase(database));
        builder.Services.AddSingleton<TimeProvider>(new Clock());
        builder.Services.AddScoped<IMemoryStore, MemoryStore>();
        builder.Services.AddScoped<MemoryMapService>();
        await using var app = builder.Build(); app.MapControllers(); await app.StartAsync();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AegisDbContext>();
            var ana = new MemoryEntity("Ana Souza", "PERSON", Now.AddDays(-3));
            var clinic = new MemoryEntity("Clínica Central", "PLACE", Now.AddDays(-2));
            var fact = new MemoryRecord("Ana trabalha na Clínica Central.", null, null, Now.AddDays(-1));
            var link = new MemoryRelation(ana.Id, "WORKS_AT", clinic.Id, null, null, Now.AddDays(-1));
            db.MemoryEntities.AddRange(ana, clinic); db.MemoryRecords.Add(fact); db.MemoryRelations.Add(link);
            db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(link.Id, fact.Id, Now));
            await db.SaveChangesAsync();
        }

        using var client = app.GetTestClient();
        var response = await client.GetAsync("/api/memory/map");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("generatedAt", out _));
        Assert.True(body.TryGetProperty("truncated", out var truncated) && truncated.ValueKind == JsonValueKind.False);
        Assert.Equal(2, body.GetProperty("nodes").GetArrayLength());
        var node = body.GetProperty("nodes").EnumerateArray().First(n => n.GetProperty("name").GetString() == "Ana Souza");
        Assert.True(node.TryGetProperty("isOwner", out _) && node.TryGetProperty("createdAt", out _));
        var linkJson = body.GetProperty("links").EnumerateArray().Single();
        Assert.Equal("WORKS_AT", linkJson.GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, linkJson.GetProperty("certainty").ValueKind);
        Assert.Equal(JsonValueKind.Null, linkJson.GetProperty("validUntil").ValueKind);
        var fact0 = node.GetProperty("facts").EnumerateArray().Single();
        Assert.Equal(JsonValueKind.Null, fact0.GetProperty("saidBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, fact0.GetProperty("certainty").ValueKind);
        Assert.True(body.TryGetProperty("unlinked", out var unlinked) && unlinked.GetArrayLength() == 0);
        Assert.False(body.TryGetProperty("Nodes", out _), "names are camelCase");
    }
}
