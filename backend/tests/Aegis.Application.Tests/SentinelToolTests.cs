// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Sentinels;
using Aegis.Application.Tools;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class SentinelToolTests
{
    [Fact]
    public async Task CreateDelegatesCadenceAndAllowsARealReferenceFromThisConversation()
    {
        var service = new FakeService();
        var references = new SentinelToolReferences(TimeProvider.System);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "Me avise quando chegar o resultado no Gmail.", "hands_free");
        var create = new SentinelCreateTool(service, references);
        var update = new SentinelUpdateTool(service, references);
        var result = await create.ExecuteAsync(Args(new { objective = context.UserContent }), context);

        Assert.True(result.Success);
        Assert.Equal(context.ConversationId, service.CreatedIn);
        Assert.Equal(new[] { "gmail" }, service.RequestedSources);
        Assert.Null(service.RequestedCadence);
        Assert.Null(service.RequestedEndsAt);
        Assert.Equal(context.UserContent, service.RequestedObjective);

        var change = Args(new { sentinelId = service.Sentinel.Id, state = "paused" });
        Assert.Equal("sentinel_reference_required", (await update.ExecuteAsync(change, context with { ConversationId = Guid.NewGuid() })).ErrorCode);
        Assert.Equal(0, service.Updates);
        Assert.True((await update.ExecuteAsync(change, context)).Success);
        Assert.Equal("paused", service.Sentinel.State);
    }

    [Fact]
    public async Task GeneralGmailActivationUsesTheSameControlsAndRequiresAUserTurn()
    {
        var service = new FakeService();
        var references = new SentinelToolReferences(TimeProvider.System);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(),
            "Ative o acompanhamento geral do Gmail.", "hands_free");
        var enable = new SentinelEnableGeneralGmailTool(service, references);
        var list = new SentinelListTool(service, references);
        var update = new SentinelUpdateTool(service, references);
        var noArguments = Args(new { });

        Assert.Equal("sentinel_user_intent_required",
            (await enable.ExecuteAsync(noArguments, context with { UserMessageId = Guid.Empty })).ErrorCode);
        Assert.Equal("invalid_tool_arguments",
            (await enable.ExecuteAsync(Args(new { objective = "Outro assunto" }), context)).ErrorCode);
        Assert.Equal(0, service.GeneralEnables);

        var enabled = await enable.ExecuteAsync(noArguments, context);
        Assert.True(enabled.Success);
        using var result = JsonDocument.Parse(enabled.Content);
        Assert.True(result.RootElement.GetProperty("sentinel").GetProperty("isGeneral").GetBoolean());
        Assert.Null(service.CreatedIn);

        var pause = Args(new { sentinelId = service.Sentinel.Id, state = "paused" });
        var anotherChat = context with { ConversationId = Guid.NewGuid() };
        Assert.Equal("sentinel_reference_required", (await update.ExecuteAsync(pause, anotherChat)).ErrorCode);
        Assert.True((await list.ExecuteAsync(noArguments, anotherChat)).Success);
        Assert.True((await update.ExecuteAsync(pause, anotherChat)).Success);
        Assert.Equal("paused", service.Sentinel.State);
    }

    [Fact]
    public async Task TechnologyNewsActivationReusesTheObservedSentinelAndKeepsCadenceAutomatic()
    {
        var service = new FakeService();
        var references = new SentinelToolReferences(TimeProvider.System);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(),
            "Quero receber notícias de tecnologia sobre chips de inferência.", "hands_free");
        var enable = new SentinelEnableTechnologyNewsTool(service, references);
        var update = new SentinelUpdateTool(service, references);
        var noArguments = Args(new { });

        Assert.Equal("sentinel_user_intent_required",
            (await enable.ExecuteAsync(noArguments, context with { UserMessageId = Guid.Empty })).ErrorCode);
        Assert.Equal("invalid_tool_arguments",
            (await enable.ExecuteAsync(Args(new { intervalMinutes = 5 }), context)).ErrorCode);
        Assert.Equal("invalid_tool_arguments",
            (await enable.ExecuteAsync(Args(new { sources = new[] { "gmail" } }), context)).ErrorCode);
        Assert.Equal("sentinel_invalid_interests",
            (await enable.ExecuteAsync(Args(new { interests = " " }), context)).ErrorCode);
        Assert.Equal(0, service.TechnologyNewsEnables);

        var enabled = await enable.ExecuteAsync(Args(new { interests = " Chips de inferência. " }), context);
        Assert.True(enabled.Success);
        Assert.Equal("Chips de inferência.", service.NewsInterests);
        using var result = JsonDocument.Parse(enabled.Content);
        var sentinel = result.RootElement.GetProperty("sentinel");
        var id = sentinel.GetProperty("id").GetGuid();
        Assert.True(sentinel.GetProperty("isGeneral").GetBoolean());
        Assert.Equal("technology_news", Assert.Single(sentinel.GetProperty("sources").EnumerateArray()).GetString());

        Assert.True((await update.ExecuteAsync(Args(new { sentinelId = id, state = "paused" }), context)).Success);
        Assert.True((await enable.ExecuteAsync(noArguments, context)).Success);
        Assert.Equal(id, service.Sentinel.Id);
        Assert.Equal("active", service.Sentinel.State);
        Assert.Equal("Chips de inferência.", service.NewsInterests);
        Assert.Equal(2, service.TechnologyNewsEnables);
        Assert.Equal(0, service.GeneralEnables);
    }

    [Fact]
    public async Task SpecificSentinelsAcceptATimeZoneAwareEndWhenCreatedOrUpdated()
    {
        var service = new FakeService();
        var references = new SentinelToolReferences(TimeProvider.System);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "Fique de olho no resultado até sexta.");
        var create = new SentinelCreateTool(service, references);
        var update = new SentinelUpdateTool(service, references);

        Assert.True((await create.ExecuteAsync(Args(new
        {
            objective = context.UserContent,
            endsAt = "2026-12-04T23:59:59-03:00"
        }), context)).Success);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 2, 59, 59, TimeSpan.Zero), service.RequestedEndsAt);
        Assert.True((await update.ExecuteAsync(Args(new
        {
            sentinelId = service.Sentinel.Id,
            endsAt = "2026-12-06T20:00:00Z"
        }), context)).Success);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero), service.RequestedEndsAt);
    }

    [Theory]
    [InlineData("2026-12-04")]
    [InlineData("2026-12-04T23:59:59")]
    [InlineData("2026-12-04T23:59:59-999:00")]
    [InlineData("até sexta")]
    public async Task AmbiguousEndDatesAreRejectedBeforeWriting(string endsAt)
    {
        var service = new FakeService();
        var tool = new SentinelCreateTool(service, new SentinelToolReferences(TimeProvider.System));
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "Fique de olho no resultado até sexta.");
        var result = await tool.ExecuteAsync(Args(new { objective = context.UserContent, endsAt }), context);

        Assert.Equal("sentinel_invalid_ends_at", result.ErrorCode);
        Assert.Null(service.CreatedIn);
    }

    [Fact]
    public async Task HistoryMustIdentifyTheActualDecisionBeforeItCanBeAcknowledged()
    {
        var service = new FakeService();
        var references = new SentinelToolReferences(TimeProvider.System);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "Pode marcar esse aviso como visto.");
        var list = new SentinelListTool(service, references);
        var history = new SentinelHistoryTool(service, references);
        var acknowledge = new SentinelAcknowledgeTool(service, references);
        var ids = Args(new { sentinelId = service.Sentinel.Id, decisionId = service.Decision.Id });

        Assert.True((await list.ExecuteAsync(Args(new { }), context)).Success);
        Assert.Equal("sentinel_reference_required", (await acknowledge.ExecuteAsync(ids, context)).ErrorCode);
        Assert.True((await history.ExecuteAsync(Args(new { sentinelId = service.Sentinel.Id }), context)).Success);
        Assert.Equal(20, service.HistoryLimit);
        Assert.Equal("sentinel_reference_required", (await acknowledge.ExecuteAsync(ids, context with { ConversationId = Guid.NewGuid() })).ErrorCode);
        Assert.Equal(0, service.Acknowledgements);
        Assert.True((await acknowledge.ExecuteAsync(ids, context)).Success);
        Assert.NotNull(service.Decision.AcknowledgedAt);
        Assert.Equal("pending", service.Decision.Completion);
    }

    [Fact]
    public async Task WritesRequireARealUserTurnAndRejectAmbiguousArguments()
    {
        var service = new FakeService();
        var tool = new SentinelCreateTool(service, new SentinelToolReferences(TimeProvider.System));
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "Monitore meu Gmail.");
        var arguments = Args(new { objective = context.UserContent });

        Assert.Equal("sentinel_user_intent_required", (await tool.ExecuteAsync(arguments, context with { UserMessageId = Guid.Empty })).ErrorCode);
        var duplicate = JsonSerializer.Deserialize<JsonElement>("""{"objective":"Monitorar Gmail","objective":"Monitorar outro Gmail"}""");
        Assert.Equal("invalid_tool_arguments", (await tool.ExecuteAsync(duplicate, context)).ErrorCode);
        Assert.Equal("invalid_tool_arguments", (await tool.ExecuteAsync(Args(new { objective = context.UserContent, sources = (string[]?)null }), context)).ErrorCode);
        Assert.Null(service.CreatedIn);
    }

    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

    private sealed class FakeService : ISentinelService
    {
        public SentinelView Sentinel { get; private set; } = new(Guid.NewGuid(), "Acompanhe o resultado", ["gmail"], 5, "active", DateTimeOffset.UnixEpoch, null);
        public SentinelHistoryItem Decision { get; private set; } = new(Guid.NewGuid(), "gmail", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, "notify", "Chegou o resultado esperado.", false, "pending", null, null, null, null);
        public Guid? CreatedIn { get; private set; }
        public string? RequestedObjective { get; private set; }
        public IReadOnlyList<string>? RequestedSources { get; private set; }
        public int? RequestedCadence { get; private set; }
        public DateTimeOffset? RequestedEndsAt { get; private set; }
        public int? HistoryLimit { get; private set; }
        public int GeneralEnables { get; private set; }
        public int TechnologyNewsEnables { get; private set; }
        public string? NewsInterests { get; private set; }
        public int Updates { get; private set; }
        public int Acknowledgements { get; private set; }

        public Task<SentinelView> CreateAsync(Guid conversationId, string objective, IReadOnlyList<string> sources,
            int? intervalMinutes, CancellationToken ct, DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null)
        {
            CreatedIn = conversationId;
            RequestedObjective = objective;
            RequestedSources = sources;
            RequestedCadence = intervalMinutes;
            RequestedEndsAt = endsAt;
            return Task.FromResult(Sentinel);
        }

        public Task<SentinelView> EnableGeneralGmailAsync(CancellationToken ct)
        {
            GeneralEnables++;
            Sentinel = Sentinel with { IsGeneral = true, State = "active" };
            return Task.FromResult(Sentinel);
        }

        public Task<SentinelView> EnableTechnologyNewsAsync(string? interests, CancellationToken ct)
        {
            TechnologyNewsEnables++;
            NewsInterests = interests ?? NewsInterests;
            Sentinel = Sentinel with { IsGeneral = true, Sources = ["technology_news"], State = "active" };
            return Task.FromResult(Sentinel);
        }

        public Task<IReadOnlyList<SentinelView>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<SentinelView>>([Sentinel]);

        public Task<SentinelView> UpdateAsync(Guid id, string? objective, IReadOnlyList<string>? sources,
            int? intervalMinutes, string? state, CancellationToken ct, DateTimeOffset? endsAt = null,
            int? maxNoticesPerDay = null, bool clearNoticeLimit = false)
        {
            Updates++;
            RequestedEndsAt = endsAt;
            Sentinel = Sentinel with { State = state ?? Sentinel.State };
            return Task.FromResult(Sentinel);
        }

        public Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(Guid id, int limit, CancellationToken ct)
        {
            HistoryLimit = limit;
            return Task.FromResult<IReadOnlyList<SentinelHistoryItem>>([Decision]);
        }

        public Task<SentinelHistoryItem> AcknowledgeAsync(Guid id, Guid decisionId, CancellationToken ct)
        {
            Acknowledgements++;
            Decision = Decision with { AcknowledgedAt = DateTimeOffset.UnixEpoch };
            return Task.FromResult(Decision);
        }
    }
}
