// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Api.Controllers;
using Aegis.Application.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class InitiativeControllerTests
{
    private sealed class Sentinels(IReadOnlyList<SentinelView> views, InitiativeStatus? status) : ISentinelService
    {
        public Task<IReadOnlyList<SentinelView>> ListAsync(CancellationToken ct) => Task.FromResult(views);
        public Task<InitiativeStatus?> InitiativeStatusAsync(Guid id, CancellationToken ct) => Task.FromResult(status);
        public Task<SentinelView> CreateAsync(Guid conversationId, string objective, IReadOnlyList<string> sources, int? intervalMinutes, CancellationToken ct,
            DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null) => throw new NotSupportedException();
        public Task<SentinelView> EnableGeneralGmailAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<SentinelView> EnableTechnologyNewsAsync(string? interests, CancellationToken ct) => throw new NotSupportedException();
        public Task<SentinelView> UpdateAsync(Guid id, string? objective, IReadOnlyList<string>? sources, int? intervalMinutes, string? state, CancellationToken ct,
            DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null, bool clearNoticeLimit = false) => throw new NotSupportedException();
        public Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(Guid id, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<SentinelHistoryItem> AcknowledgeAsync(Guid id, Guid decisionId, CancellationToken ct) => throw new NotSupportedException();
    }

    private static SentinelView View(string state, params string[] sources) => new(Guid.NewGuid(), "x", sources, 1440, state, null, null);

    [Fact]
    public async Task WithoutAnInitiativeTheScreenSaysNone()
    {
        var screen = await new InitiativeController(new Sentinels([View("active", "gmail")], null)).Get(default);
        Assert.Equal(("none", null), (screen.State, screen.Status));
    }

    [Fact]
    public async Task ThePausedInitiativeIsFoundAmongTheOtherSentinelsAndCarriesItsStatus()
    {
        var status = new InitiativeStatus([], null, 3, 10, null, PassSince: new DateOnly(2027, 1, 1), BoundDays: 14);
        var screen = await new InitiativeController(new Sentinels([View("active", "gmail"), View("paused", "initiative")], status)).Get(default);
        Assert.Equal("paused", screen.State);
        Assert.Same(status, screen.Status);
    }
}
