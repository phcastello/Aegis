// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Api.Nodes;
using Aegis.Application.Nodes;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class MusicTestStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private readonly Guid node = Guid.NewGuid(), id = Guid.NewGuid();

    private MusicTestStore Store() => new(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["MusicTest:Directory"] = directory }).Build());

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
    private const string Good = """{"schemaVersion":1,"status":"finished","ways":[{"way":"mic","musicAloneDb":-24.3,"calls":[{"distance":1,"wouldWake":true}]}]}""";

    [Fact]
    public async Task NumbersAreKeptForTheNodeAndTheSameResultCanBeSentAgain()
    {
        await Store().SaveAsync(node, id, Json(Good), default);
        await Store().SaveAsync(node, id, Json(Good), default);
        var files = Directory.GetFiles(Path.Combine(directory, node.ToString("N")), "*.json");
        Assert.Single(files);
        Assert.Equal(Good, await File.ReadAllTextAsync(files[0]));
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
    [InlineData("""{"status":"finished"}""")]
    [InlineData("""{"schemaVersion":1,"note":"this text is much too long to be a short code at all"}""")]
    [InlineData("""{"schemaVersion":1,"a_key_that_is_far_too_long_to_be_a_short_code_name":1}""")]
    public async Task OnlyNumbersAndShortCodesAreAccepted(string body)
    {
        await Assert.ThrowsAsync<NodeException>(() => Store().SaveAsync(node, id, Json(body), default));
        Assert.False(Directory.Exists(Path.Combine(directory, node.ToString("N"))) && Directory.GetFiles(Path.Combine(directory, node.ToString("N"))).Length > 0);
    }

    [Fact]
    public async Task AnOversizedBodyIsRefused()
    {
        var big = "{\"schemaVersion\":1,\"x\":[" + string.Join(",", Enumerable.Repeat("1234567.5", MusicTestStore.MaximumBytes / 6)) + "]}";
        await Assert.ThrowsAsync<NodeException>(() => Store().SaveAsync(node, id, Json(big), default));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
