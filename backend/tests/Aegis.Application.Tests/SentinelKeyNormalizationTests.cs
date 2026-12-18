// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

// Synthetic calendar change and a fake model only: the model returns keys the way the real model wrote them.
public sealed class SentinelKeyNormalizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("2026-12-19T15:30", "2026-12-19t15-30")]
    [InlineData("2026-12-18T17:00-03:00 conflito com Dentista 17:30", "2026-12-18t17-00-03-00-conflito-com-dentista-17-30")]
    [InlineData("2026-12-20 dia inteiro", "2026-12-20-dia-inteiro")]
    [InlineData("Sala 2, 19/12 12:00", "sala-2-19-12-12-00")]
    public async Task CalendarMaterialKeysWrittenInProseStillNotify(string materialKey, string expected)
    {
        var assessment = await AssessCalendarAsync(Output(materialKey));

        Assert.Equal("notify", assessment.Outcome);
        Assert.Equal("material_change", assessment.Reason);
        Assert.Equal(expected, assessment.MaterialKey);
        Assert.Equal("reuniao-equipe-2026-12-19", assessment.FactKey);
    }

    [Fact]
    public async Task SameStateWithDifferentWordingKeepsItsMaterialKey()
    {
        var first = await AssessCalendarAsync(Output("Sala 2, 19/12 12:00"));
        var second = await AssessCalendarAsync(Output("sala 2 19/12 12:00."));

        Assert.NotNull(first.MaterialKey);
        Assert.Equal(first.MaterialKey, second.MaterialKey);
    }

    [Fact]
    public async Task DifferentStatesKeepDifferentMaterialKeys()
    {
        Assert.NotEqual((await AssessCalendarAsync(Output("Sala 2, 19/12 12:00"))).MaterialKey,
            (await AssessCalendarAsync(Output("Sala 12, 19/12 12:00"))).MaterialKey);
        Assert.NotEqual((await AssessCalendarAsync(Output("2026-12-19T15:30"))).MaterialKey,
            (await AssessCalendarAsync(Output("2026-12-19T15:00"))).MaterialKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    [InlineData("--__")]
    public async Task EmptyOrGarbageMaterialKeyStaysUnverified(string materialKey)
    {
        var assessment = await AssessCalendarAsync(Output(materialKey));

        Assert.Equal("silent", assessment.Outcome);
        Assert.Equal("unverified_evidence", assessment.Reason);
    }

    private static string Output(string materialKey) => JsonSerializer.Serialize(new
    {
        outcome = "notify",
        reason = "material_change",
        factKey = "reuniao-equipe-2026-12-19",
        materialKey,
        completion = "unknown",
        summary = "Reunião de equipe foi para 19/12 às 15:30.",
        quote = "Reunião de equipe",
        recheckAt = (string?)null,
        expiresAt = (string?)null,
    });

    private static Task<SentinelAssessment> AssessCalendarAsync(string modelResponse) =>
        new SentinelEvaluator(new TestModel(modelResponse)).AssessCalendarAsync(
            new SentinelObservation("cal-1", "work", Now, "Agenda", "calendar",
                "Reunião de equipe mudou para 19/12 às 15:30.", false, null),
            [], Now, default);

    private sealed class TestModel(string response) : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelToolResponse(response, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
