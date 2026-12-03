using System.Text.Json;
using Aegis.Application.Nodes;
using Aegis.Infrastructure.Nodes;
using Aegis.Application.Observability;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ReminderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfiguredPersonalPhoneOwnsTheVisualFallbackUnlessItHasOptedOut(bool phoneReceivesReminders)
    {
        using var f = new Fixture();
        var phone = f.AddNode(NodePlatform.Android, online: false);
        f.Background.Nodes.Add(phone.Id);
        phone.SetReceiveReminders(phoneReceivesReminders, f.Clock.GetUtcNow());
        var desktop = f.AddNode(NodePlatform.Windows, priority: 100);
        var profile = new NodeLocationProfile(phone.Id);
        profile.Select(true);
        f.Db.Set<NodeLocationProfile>().Add(profile);
        await f.Create();
        f.Clock.Advance(TimeSpan.FromHours(1));

        await using var processing = new AegisDbContext(f.DbOptions);
        Assert.True(await f.CreateProcessor(processing, useRegistry: true).ProcessNextAsync());
        Assert.Equal(phoneReceivesReminders ? phone.Id : desktop.Id, Assert.Single(f.Native.Commands).NodeId);
    }

    [Fact]
    public async Task ToolFreezesTheSpokenFrameWithoutChangingThePushAndInvalidatesItOnEdit()
    {
        using var f = new Fixture();
        f.AddNode();
        await f.Db.SaveChangesAsync();
        const string text = "estudar para a prova de recuperação de sistemas distribuídos";
        var input = JsonSerializer.SerializeToElement(new { text, dueAt = f.Due, spokenFrame = "Tá na hora de {texto}." });
        var create = new ReminderCreateTool(f.Service);
        var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "Me lembra de estudar pra recuperação");
        Assert.True((await create.ExecuteAsync(input, context)).Success);
        var reminder = await f.Db.Reminders.SingleAsync();
        Assert.Equal(text, reminder.Text);
        Assert.Equal("Tá na hora de " + text + ".", SpokenReminderMessage.Compose(reminder));

        var moved = await f.Service.ChangeAsync(f.Conversation, reminder.Id, null, f.Due, false, default);
        Assert.Equal("Tá na hora de {texto}.", moved.SpokenFrame);
        var same = await f.Service.ChangeAsync(f.Conversation, reminder.Id, text, f.Due, false, default);
        Assert.Equal(moved.SpokenFrame, same.SpokenFrame);
        var edited = await f.Service.ChangeAsync(f.Conversation, reminder.Id, "levar o livro", null, false, default);
        Assert.Null(edited.SpokenFrame);
        Assert.Equal("levar o livro", SpokenReminderMessage.Compose(edited));
        f.Clock.Advance(TimeSpan.FromHours(1));
        Assert.True(await f.Processor.ProcessNextAsync());
        Assert.Equal("levar o livro", Assert.Single(f.Native.Commands).Command.Input.Body);
    }

    [Fact]
    public void SeriesAndGeographicOccurrencesRetainTheirSpokenFrameAndDictatedText()
    {
        var now = DateTimeOffset.Parse("2026-12-03T12:00:00Z");
        const string text = "Sala B (bloco 2).";
        var series = new ReminderSeries(text, "UTC", new() { StartDate = "2026-12-04" }, null, now,
            spokenFrame: "Anotei um recado. {texto}.");
        var occurrence = Reminder.ForSeries(series, series.Next(now)!, now);
        Assert.Equal("Anotei um recado. " + text, SpokenReminderMessage.Compose(occurrence));
        Assert.Equal(text, occurrence.Text);
        var node = Guid.NewGuid();
        var place = Guid.NewGuid();
        var rule = new GeographicReminderRule(text, [place], node, "enter", false, null, null, "UTC", now, spokenFrame: "{texto}");
        var geo = Reminder.CreateGeographic(Guid.NewGuid(), Guid.NewGuid(), node, rule.Text, now, "UTC", now, spokenFrame: rule.SpokenFrame);
        Assert.Equal(text, SpokenReminderMessage.Compose(geo));
        rule.Change(text, [place], node, "enter", false, null, null, "UTC", now);
        Assert.Equal("{texto}", rule.SpokenFrame);
        rule.Change("outro recado", [place], node, "enter", false, null, null, "UTC", now);
        Assert.Null(rule.SpokenFrame);
    }

    [Theory]
    [InlineData("Sem espaço reservado")]
    [InlineData("{texto} {texto}")]
    [InlineData("{texto} {outra}")]
    public void FrameCannotDropOrDuplicateTheOriginal(string frame) =>
        Assert.Throws<ArgumentException>(() => Reminder.ValidateSpokenFrame(frame));

    [Theory]
    [InlineData("Levar a carteira antes de sair.", "Lembre-se de levar a carteira antes de sair: {texto}", "Lembre-se de Levar a carteira antes de sair.")]
    [InlineData("ler", "Quando for reler, {texto}", "Quando for reler, ler")]
    public void SpokenLeadKeepsOnlyTheDictatedCopyOfAnEchoedTask(string task, string frame, string expected) =>
        Assert.Equal(expected, SpokenReminderMessage.Compose(task, frame));

    [Theory]
    [InlineData("Ei, lembre-se de {texto}")]
    [InlineData("Boa notícia, {texto}")]
    [InlineData("Lembre-se de {texto}!")]
    public void EmotiveFramesDoNotChangeDictatedWords(string frame)
    {
        const string literal = "Parabéns, Ana!";
        Assert.Equal(literal, SpokenReminderMessage.Compose(literal, frame));
        Assert.Equal(literal, SpokenReminderMessage.Compose(literal, "{texto}"));
    }

    [Fact]
    public async Task CreationRequiresNotificationNodeEvenWithLegacySubscription()
    {
        using var f = new Fixture();
        var tool = new ReminderCreateTool(f.Service);
        var args = JsonSerializer.SerializeToElement(new { text = "teste", dueAt = f.Due });
        var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "me lembra daqui um minuto de testar");
        f.Db.PushSubscriptions.Add(new PushSubscription("https://fcm.googleapis.com/legacy", "key", "auth", Guid.NewGuid(), null, f.Clock.GetUtcNow()));
        await f.Db.SaveChangesAsync();
        var result = await tool.ExecuteAsync(args, context);
        Assert.False(result.Success);
        Assert.Equal("notifications_unavailable", JsonDocument.Parse(result.Content).RootElement.GetProperty("error").GetString());
        Assert.Empty(f.Db.Reminders);
        f.AddNode(online: false); await f.Db.SaveChangesAsync();
        Assert.True((await tool.ExecuteAsync(args, context)).Success);
        Assert.Single(f.Db.Reminders);
    }

    [Fact]
    public async Task CreationRequiresPersistedCapabilityAndFutureAbsoluteTimeButNoWebPush()
    {
        using var f = new Fixture();
        await Assert.ThrowsAsync<ReminderException>(() => f.Service.CreateAsync(f.Conversation, "ração", f.Due, default));
        var node = f.AddNode(online: false); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "ração", "2026-10-01T18:00:00", default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "ração", "2026-09-26T18:00:00-03:00", default));
        node.SetEnabled(false, f.Clock.GetUtcNow()); await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ReminderException>(() => f.Service.CreateAsync(f.Conversation, "ração", f.Due, default));
        node.SetEnabled(true, f.Clock.GetUtcNow()); await f.Db.SaveChangesAsync();
        var r = await f.Service.CreateAsync(f.Conversation, "ração", f.Due, default);
        Assert.Equal(DateTimeOffset.Parse("2026-09-27T14:00:00Z"), r.DueAtUtc);
        Assert.Equal("America/Sao_Paulo", r.TimeZoneId); Assert.Equal(f.Conversation, r.SourceConversationId);
        Assert.Empty(f.Db.PushSubscriptions);
    }
    [Fact]
    public async Task TextAndTimeCanChangeAndCancelIsIdempotent()
    {
        using var f = new Fixture();
        var r = await f.Create();
        r = await f.Service.ChangeAsync(f.Conversation, r.Id, "documento e caneta", "2026-09-27T12:00:00-03:00", false, default);
        Assert.Equal("documento e caneta", r.Text);
        Assert.Equal(DateTimeOffset.Parse("2026-09-27T15:00:00Z"), r.DueAtUtc);
        r = await f.Service.ChangeAsync(f.Conversation, r.Id, null, null, true, default);
        Assert.Equal(ReminderStatus.Cancelled, r.Status);
        var cancelled = r.CancelledAt;
        r = await f.Service.ChangeAsync(f.Conversation, r.Id, null, null, true, default);
        Assert.Equal(cancelled, r.CancelledAt);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.ChangeAsync(f.Conversation, r.Id, "X", null, false, default));
    }
    [Fact]
    public async Task ListIsOrderedBoundedAndFiltersExclusiveUpperBound()
    {
        using var f = new Fixture();
        await f.Create();
        for (var i = 1; i <= 3; i++) await f.Service.CreateAsync(f.Conversation, $"item{i}", $"2026-09-27T{14+i:00}:00:00Z", default);
        var items = await f.Service.ListAsync(f.Conversation, "2026-09-27T15:00:00Z", "2026-09-27T17:00:00Z", 1, default);
        Assert.Equal(2, items.Count); // one extra only to expose hasMore
        Assert.Equal("item1", items[0].Text);
        Assert.Equal("item2", items[1].Text);
        Assert.True(await f.Store.WasObservedAsync(f.Conversation, items[0].Id, f.Clock.GetUtcNow(), default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.ListAsync(f.Conversation, null, null, 500, default));
    }
    [Fact]
    public async Task ReferencesMustBeObservedInSameConversationAndExpireWithInjectedClock()
    {
        using var f = new Fixture(); var r = await f.Create();
        await Assert.ThrowsAsync<ReminderException>(() => f.Service.ChangeAsync(Guid.NewGuid(), r.Id, "X", null, false, default));
        await Assert.ThrowsAsync<ReminderException>(() => f.Service.ChangeAsync(f.Conversation, Guid.NewGuid(), "X", null, false, default));
        f.Clock.Advance(TimeSpan.FromMinutes(31));
        await Assert.ThrowsAsync<ReminderException>(() => f.Service.ChangeAsync(f.Conversation, r.Id, "X", null, false, default));
        await f.Service.ListAsync(f.Conversation, null, null, 20, default);
        Assert.Equal("X", (await f.Service.ChangeAsync(f.Conversation, r.Id, "X", null, false, default)).Text);
    }
    [Fact]
    public async Task ToolsReturnActualResultsAndRejectUnknownOrInvalidFields()
    {
        using var f = new Fixture(); f.AddNode(); await f.Db.SaveChangesAsync();
        var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "me lembra");
        var create = new ReminderCreateTool(f.Service);
        Assert.False((await create.ExecuteAsync(JsonSerializer.SerializeToElement(new { text = "X", dueAt = f.Due, unexpected = true }), context)).Success);
        Assert.False((await create.ExecuteAsync(JsonSerializer.SerializeToElement(new { text = 4, dueAt = f.Due }), context)).Success);
        Assert.True((await create.ExecuteAsync(JsonSerializer.SerializeToElement(new { text = "X", dueAt = f.Due }), context)).Success);
        var list = await new ReminderListTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { }), context);
        Assert.True(list.Success);
        var id = JsonDocument.Parse(list.Content).RootElement.GetProperty("reminders")[0].GetProperty("reminderId").GetGuid();
        Assert.True((await new ReminderUpdateTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderId = id, text = "Y" }), context)).Success);
        Assert.True((await new ReminderCancelTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderId = id }), context)).Success);
    }
    [Theory]
    [InlineData(NodePlatform.Windows, false, "live_websocket", "success")]
    [InlineData(NodePlatform.Android, false, "live_websocket", "success")]
    [InlineData(NodePlatform.Android, true, "fcm", "accepted")]
    public async Task WorkerWaitsUntilDueThenDispatchesOneNativeCommand(NodePlatform platform, bool background, string transport, string status)
    {
        using var f = new Fixture(); var node = f.AddNode(platform, online: !background);
        if (background) f.Background.Nodes.Add(node.Id);
        var r = await f.Create();
        Assert.False(await f.Processor.ProcessNextAsync()); Assert.Empty(f.Native.Commands);
        f.Clock.Advance(TimeSpan.FromHours(1));
        Assert.True(await f.Processor.ProcessNextAsync()); Assert.False(await f.Processor.ProcessNextAsync());
        var command = Assert.Single(f.Native.Commands);
        Assert.Equal("notification.show", command.Command.Capability); Assert.Equal(1, command.Command.CapabilityVersion);
        Assert.Equal("Aegis", command.Command.Input.Title); Assert.Equal("ração", command.Command.Input.Body);
        Assert.Equal(node.Id, command.NodeId);
        var actual = await f.Db.Reminders.FindAsync(r.Id);
        Assert.Equal(ReminderStatus.Triggered, actual!.Status); Assert.Equal(f.Clock.GetUtcNow(), actual.TriggeredAt);
        var attempt = Assert.Single(f.Db.ReminderDeliveryAttempts);
        Assert.NotNull(attempt.AcceptedAt); Assert.Equal(status, attempt.Result); Assert.Equal(transport, attempt.Transport);
        Assert.Equal(command.Command.CommandId, attempt.CommandId); Assert.Empty(f.Db.PushSubscriptions);
    }
    [Fact]
    public async Task ReminderWithinLateWindowSurvivesDowntimeAndCancelledReminderNeverFires()
    {
        using var f = new Fixture(); var cancelled = await f.Create();
        await f.Service.ChangeAsync(f.Conversation, cancelled.Id, null, null, true, default);
        var overdue = await f.Service.CreateAsync(f.Conversation, "overdue", f.Due, default);
        f.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(7));
        Assert.True(await f.Processor.ProcessNextAsync()); Assert.Single(f.Native.Commands);
        Assert.Equal("overdue", f.Native.Commands[0].Command.Input.Body);
        Assert.False(await f.Processor.ProcessNextAsync());
    }
    [Fact]
    public async Task ExpiredLeaseRecoversButActiveLeaseCannotBeClaimedAgain()
    {
        using var f = new Fixture(); await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        Assert.False(await f.Processor.ProcessNextAsync());
        f.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.True(await f.Processor.ProcessNextAsync()); Assert.Single(f.Native.Commands);
    }
    [Fact]
    public async Task PriorityChoosesBackgroundAndroidOverLiveWindowsWithoutBroadcast()
    {
        using var f = new Fixture(); f.AddNode(priority: 10);
        var phone = f.AddNode(NodePlatform.Android, online: false, priority: 20); f.Background.Nodes.Add(phone.Id);
        await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Equal(phone.Id, Assert.Single(f.Native.Commands).NodeId);
        Assert.Equal("fcm", Assert.Single(f.Db.ReminderDeliveryAttempts).Transport);
    }
    [Fact]
    public async Task UnavailablePrimaryFallsBackToLiveWindows()
    {
        using var f = new Fixture(); var pc = f.AddNode(priority: 10);
        f.AddNode(NodePlatform.Android, online: false, priority: 20);
        await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Equal(pc.Id, Assert.Single(f.Native.Commands).NodeId);
    }
    [Fact]
    public async Task ConfirmedFcmRouteFailureAllowsRetryOnWindows()
    {
        using var f = new Fixture(); var pc = f.AddNode(priority: 10);
        var phone = f.AddNode(NodePlatform.Android, online: false, priority: 20); f.Background.Nodes.Add(phone.Id);
        f.Native.Results.Enqueue("unavailable"); f.Native.AfterSend = id => f.Background.Nodes.Remove(id);
        await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Equal(phone.Id, Assert.Single(f.Native.Commands).NodeId);
        var first = Assert.Single(f.Db.ReminderDeliveryAttempts); Assert.Equal("fcm", first.Transport); Assert.False(first.OutcomeAmbiguous);
        f.Native.AfterSend = null; f.Clock.Advance(TimeSpan.FromSeconds(10)); await f.Processor.ProcessNextAsync();
        Assert.Equal(pc.Id, f.Native.Commands[1].NodeId); Assert.Equal(ReminderStatus.Triggered, Assert.Single(f.Db.Reminders).Status);
    }
    [Fact]
    public async Task NoReachableNodeRetriesThenNewRouteDelivers()
    {
        using var f = new Fixture(); var pc = f.AddNode(online: false); await f.Create();
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Empty(f.Native.Commands); Assert.Equal("no_eligible_node", Assert.Single(f.Db.ReminderDeliveryAttempts).Result);
        Assert.Equal(ReminderStatus.Scheduled, Assert.Single(f.Db.Reminders).Status);
        Assert.False(await f.Processor.ProcessNextAsync());
        f.Clock.Advance(TimeSpan.FromSeconds(10)); f.Live.Nodes[pc.Id] = [new("notification.show", 1)];
        await f.Processor.ProcessNextAsync(); Assert.Single(f.Native.Commands);
        Assert.Equal(ReminderStatus.Triggered, Assert.Single(f.Db.Reminders).Status);
    }
    [Fact]
    public async Task GlobalAcknowledgementStopsRetryAndRetainsHistory()
    {
        using var f = new Fixture(); var reminder = await f.Create();
        f.Native.Results.Enqueue("timeout");
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var before = await f.Db.ReminderDeliveryAttempts.AsNoTracking().ToListAsync();
        Assert.Single(before, a => a.RetryAt != null);
        await f.Store.LockedAsync(reminder.Id, r => { r.Acknowledge(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        var acknowledged = f.Clock.GetUtcNow(); f.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(await f.Processor.ProcessNextAsync()); Assert.Single(f.Native.Commands);
        var actual = (await f.Db.Reminders.FindAsync(reminder.Id))!;
        Assert.Equal(acknowledged, actual.AcknowledgedAt); Assert.Equal(ReminderStatus.Triggered, actual.Status);
        Assert.Null(actual.CancelledAt); Assert.Null(actual.LeaseId); Assert.False(actual.CanClaim(f.Clock.GetUtcNow()));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await f.Db.ReminderDeliveryAttempts.AsNoTracking().ToListAsync()));
    }
    [Fact]
    public async Task PreviouslyAcknowledgedScheduledRowsCannotBeListedOrClaimed()
    {
        using var f = new Fixture(); var reminder = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1));
        await f.Processor.ProcessNextAsync();
        await f.Store.LockedAsync(reminder.Id, r => { r.Acknowledge(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        var original = (await f.Db.Reminders.FindAsync(reminder.Id))!.AcknowledgedAt;
        // Reproduce rows acknowledged before ACK stopped scheduling retries.
        f.Db.Entry((await f.Db.Reminders.FindAsync(reminder.Id))!).Property(r => r.Status).CurrentValue = ReminderStatus.Scheduled;
        await f.Db.SaveChangesAsync();
        Assert.Empty(await f.Store.ListAsync(null, null, 20, default));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        await f.Store.LockedAsync(reminder.Id, r => { r.Acknowledge(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        var actual = (await f.Db.Reminders.FindAsync(reminder.Id))!;
        Assert.Equal(original, actual.AcknowledgedAt); Assert.Equal(ReminderStatus.Triggered, actual.Status);
    }

    [Fact]
    public async Task AcknowledgementDuringProcessingReleasesLeaseWithoutCancelOrRecoverySend()
    {
        using var f = new Fixture(); var reminder = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1));
        var claim = (await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default))!.Value;
        await f.Store.LockedAsync(reminder.Id, r => {
            r.BeginTrigger(f.Clock.GetUtcNow()); Assert.Equal(ReminderStatus.Processing, r.Status);
            r.Acknowledge(f.Clock.GetUtcNow());
            Assert.False(r.OwnsLease(claim.LeaseId));
            r.Finish(f.Clock.GetUtcNow().AddSeconds(10), false, f.Clock.GetUtcNow());
            Assert.Equal(ReminderStatus.Triggered, r.Status);
            return Task.FromResult(true);
        }, default);
        f.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        Assert.False(await f.Processor.ProcessNextAsync()); Assert.Empty(f.Native.Commands);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnavailableOrDefiniteFailuresExhaustFiveAttemptsWithBackoff(bool reachable)
    {
        using var f = new Fixture(); f.AddNode(online: reachable); await f.Create();
        for (var i = 0; i < 6; i++) f.Native.Results.Enqueue("permission_denied");
        f.Clock.Advance(TimeSpan.FromHours(1));
        foreach (var seconds in new[] { 0, 10, 30, 120, 300 }) { f.Clock.Advance(TimeSpan.FromSeconds(seconds)); Assert.True(await f.Processor.ProcessNextAsync()); }
        Assert.Equal(5, f.Db.ReminderDeliveryAttempts.Count()); Assert.Equal(reachable ? 5 : 0, f.Native.Commands.Count);
        Assert.Equal(ReminderStatus.Failed, Assert.Single(f.Db.Reminders).Status); Assert.False(await f.Processor.ProcessNextAsync());
    }
    [Fact]
    public async Task TargetRevalidationRejectsDisableAndRetryResolvesAnotherNode()
    {
        using var f = new Fixture(); var primary = f.AddNode(priority: 20); var fallback = f.AddNode(priority: 10);
        f.Resolver.BeforeReturn = async () => { primary.SetEnabled(false, f.Clock.GetUtcNow()); await f.Db.SaveChangesAsync(); };
        await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Empty(f.Native.Commands); Assert.Equal("unavailable", Assert.Single(f.Db.ReminderDeliveryAttempts).Result);
        f.Resolver.BeforeReturn = null; f.Clock.Advance(TimeSpan.FromSeconds(10)); await f.Processor.ProcessNextAsync();
        Assert.Equal(fallback.Id, Assert.Single(f.Native.Commands).NodeId);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MissingPersistedCapabilityAndRevokedNodesCannotUnlockCreation(bool revoked)
    {
        using var f = new Fixture(); var node = f.AddNode();
        if (revoked) node.Revoke(f.Clock.GetUtcNow()); else f.Db.NodeCapabilities.RemoveRange(f.Db.NodeCapabilities.Local);
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ReminderException>(() => f.Service.CreateAsync(f.Conversation, "X", f.Due, default));
        Assert.Empty(f.Db.Reminders);
    }
    [Fact]
    public async Task AcknowledgementAndOpeningAreDistinctAndIdempotent()
    {
        using var f = new Fixture(); var r = await f.Create();
        Assert.Throws<ArgumentException>(() => r.Acknowledge(f.Clock.GetUtcNow()));
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        await f.Store.LockedAsync(r.Id, r => { r.Open(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        r = (await f.Db.Reminders.FindAsync(r.Id))!;
        Assert.NotNull(r.OpenedAt); Assert.Null(r.AcknowledgedAt);
        await f.Store.LockedAsync(r.Id, r => { r.Acknowledge(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        r = (await f.Db.Reminders.FindAsync(r.Id))!; var first = r.AcknowledgedAt; var updated = r.UpdatedAt;
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        await f.Store.LockedAsync(r.Id, r => { r.Acknowledge(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        Assert.Equal(first, (await f.Db.Reminders.FindAsync(r.Id))!.AcknowledgedAt);
        Assert.Equal(updated, (await f.Db.Reminders.FindAsync(r.Id))!.UpdatedAt);
    }
    [Fact]
    public void SignedInteractionIsBoundToReminderActionAndExpiry()
    {
        var clock = new TestClock(); var protection = new EphemeralDataProtectionProvider(); var tokens = new LegacyReminderInteractionTokens(protection, clock);
        var id = Guid.NewGuid(); var token = LegacyReminderTokenFixture.Create(protection, clock, id, "acknowledge");
        Assert.True(tokens.Validate(token, id, "acknowledge"));
        Assert.False(tokens.Validate(token, id, "open")); Assert.False(tokens.Validate(token, Guid.NewGuid(), "acknowledge"));
        Assert.False(tokens.Validate(token + "tamper", id, "acknowledge"));
        clock.Advance(TimeSpan.FromDays(31)); Assert.False(tokens.Validate(token, id, "acknowledge"));
    }
    [Fact]
    public async Task RecoverySkipsPersistedAcceptance()
    {
        using var f = new Fixture(); var r = await f.Create(); var node = Assert.Single(f.Db.Nodes);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default);
        var accepted = new ReminderDeliveryAttempt(r.Id, 1, node.Id, Guid.NewGuid(), f.Clock.GetUtcNow().AddSeconds(300), f.Clock.GetUtcNow());
        accepted.Complete("accepted", "fcm", false, null, f.Clock.GetUtcNow());
        f.Db.ReminderDeliveryAttempts.Add(accepted); await f.Db.SaveChangesAsync();
        f.Clock.Advance(TimeSpan.FromMinutes(3)); await f.Processor.ProcessNextAsync();
        Assert.Empty(f.Native.Commands); Assert.Single(f.Db.ReminderDeliveryAttempts); Assert.Equal(ReminderStatus.Triggered, Assert.Single(f.Db.Reminders).Status);
    }
    [Fact]
    public async Task RestartAfterLostOutcomeReusesCommandAndDuplicateCompletesReminder()
    {
        using var f = new Fixture(); var r = await f.Create(); var node = Assert.Single(f.Db.Nodes);
        f.Clock.Advance(TimeSpan.FromHours(1));
        f.Native.ThrowAfterSend = true;
        await Assert.ThrowsAsync<IOException>(() => f.Processor.ProcessNextAsync());
        var first = Assert.Single(f.Native.Commands); Assert.Null(Assert.Single(f.Db.ReminderDeliveryAttempts).CompletedAt);
        f.AddNode(priority: 50); await f.Db.SaveChangesAsync(); // Ambiguous send cannot migrate to a higher-priority Node.
        f.Clock.Advance(TimeSpan.FromMinutes(3)); f.Native.ThrowAfterSend = false; f.Native.Results.Enqueue("duplicate");
        await using var restarted = new AegisDbContext(f.DbOptions);
        var processor = f.CreateProcessor(restarted);
        Assert.True(await processor.ProcessNextAsync()); Assert.Equal(2, f.Native.Commands.Count);
        Assert.Equal(first, f.Native.Commands[1]);
        var attempts = await restarted.ReminderDeliveryAttempts.OrderBy(a => a.Attempt).ToListAsync();
        Assert.Equal("outcome_unknown", attempts[0].Result); Assert.Equal("duplicate", attempts[1].Result);
        Assert.Equal(attempts[0].CommandId, attempts[1].CommandId); Assert.Equal(node.Id, attempts[1].NodeId);
        Assert.Equal(ReminderStatus.Triggered, (await restarted.Reminders.SingleAsync()).Status);
    }
    [Fact]
    public async Task TimeoutKeepsCommandAndTargetEvenWhenRouteDisappears()
    {
        using var f = new Fixture(); var r = await f.Create(); var node = Assert.Single(f.Db.Nodes);
        f.Native.Results.Enqueue("timeout"); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        f.Live.Nodes.Remove(node.Id); f.AddNode(priority: 50); await f.Db.SaveChangesAsync();
        f.Clock.Advance(TimeSpan.FromSeconds(10)); await f.Processor.ProcessNextAsync();
        Assert.Single(f.Native.Commands);
        Assert.All(f.Db.ReminderDeliveryAttempts, a => { Assert.Equal(node.Id, a.NodeId); Assert.Equal(f.Native.Commands[0].Command.CommandId, a.CommandId); });
        f.Live.Nodes[node.Id] = [new("notification.show", 1)]; f.Clock.Advance(TimeSpan.FromSeconds(30));
        f.Native.Results.Enqueue("duplicate"); await f.Processor.ProcessNextAsync();
        Assert.Equal(2, f.Native.Commands.Count); Assert.Equal(ReminderStatus.Triggered, Assert.Single(f.Db.Reminders).Status);
    }
    [Fact]
    public async Task ExpiredAmbiguityCannotFallbackAfterRestart()
    {
        using var f = new Fixture(); await f.Create(); f.Native.ThrowAfterSend = true;
        f.Clock.Advance(TimeSpan.FromHours(1)); await Assert.ThrowsAsync<IOException>(() => f.Processor.ProcessNextAsync());
        f.Clock.Advance(TimeSpan.FromMinutes(6)); await f.Processor.ProcessNextAsync();
        Assert.Single(f.Native.Commands); Assert.Equal("expired", f.Db.ReminderDeliveryAttempts.OrderBy(a => a.Attempt).Last().Result);
        Assert.Equal(ReminderStatus.Failed, Assert.Single(f.Db.Reminders).Status); Assert.False(await f.Processor.ProcessNextAsync());
    }
    [Fact]
    public async Task LastListOrderSurvivesTimeUpdateAndTimezoneCanBeAudited()
    {
        using var f = new Fixture(); var first = await f.Create();
        var second = await f.Service.CreateAsync(f.Conversation, "second", "2026-09-27T16:00:00Z", default, "Europe/London");
        Assert.Equal("Europe/London", second.TimeZoneId);
        await f.Service.ListAsync(f.Conversation, null, null, 20, default);
        await f.Service.ChangeAsync(f.Conversation, first.Id, null, "2026-09-27T17:00:00Z", false, default);
        var context = await f.Service.GetContextAsync(f.Conversation, default);
        Assert.NotNull(context);
        Assert.True(context.IndexOf(first.Id.ToString(), StringComparison.Ordinal) < context.IndexOf(second.Id.ToString(), StringComparison.Ordinal));
        f.Clock.Advance(TimeSpan.FromMinutes(31)); Assert.Null(await f.Service.GetContextAsync(f.Conversation, default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "X", f.Due, default, "Invented/Timezone"));
    }
    [Fact]
    public async Task NativePayloadStaysUnderProtocolLimitWithLongUnicodeText()
    {
        using var f = new Fixture(); f.AddNode(); await f.Db.SaveChangesAsync();
        await f.Service.CreateAsync(f.Conversation, new string('漢', 600), f.Due, default);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(Assert.Single(f.Native.Commands).Command)) < 3900);
        Assert.Throws<ArgumentException>(() => new Reminder(new string('\u2028', 600), f.Clock.GetUtcNow().AddHours(1), "America/Sao_Paulo", null, f.Clock.GetUtcNow()));
    }

    [Fact]
    public async Task TriggerDelayMetricMeasuresDowntimeAndCancellationCountsOnlyOneTransition()
    {
        using var f = new Fixture();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        var delays = new List<double>(); var cancellations = new List<long>();
        listener.InstrumentPublished = (instrument, l) => { if (ReferenceEquals(instrument, f.Metrics.ReminderTriggerDelay) || ReferenceEquals(instrument, f.Metrics.RemindersCancelled)) l.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => { if (instrument.Name == "aegis_reminder_trigger_delay_ms") { Assert.Equal(0, tags.Length); delays.Add(value); } });
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => { if (instrument.Name == "aegis_reminders_cancelled_total") cancellations.Add(value); });
        listener.Start();
        var cancelled = await f.Create();
        await f.Service.ChangeAsync(f.Conversation, cancelled.Id, null, null, true, default);
        await f.Service.ChangeAsync(f.Conversation, cancelled.Id, null, null, true, default);
        await f.Service.CreateAsync(f.Conversation, "late", f.Due, default);
        f.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(7)); await f.Processor.ProcessNextAsync();
        Assert.Equal(420000, Assert.Single(delays)); Assert.Equal(1, Assert.Single(cancellations));
        Assert.All(delays, delay => Assert.True(delay >= 0));
    }

    internal sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.Parse("2026-09-27T13:00:00Z");
        public override DateTimeOffset GetUtcNow() => now;
        public override long GetTimestamp() => now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan duration) => now += duration;
    }
    internal sealed class LiveConnections : INodeConnections
    {
        public Dictionary<Guid, IReadOnlyList<NodeCapability>> Nodes { get; } = [];
        public IReadOnlyList<NodeCapability>? LiveCapabilities(Guid id) => Nodes.GetValueOrDefault(id);
        public bool IsOnline(Guid id) => Nodes.ContainsKey(id);
        public void Disconnect(Guid id, string reason) => Nodes.Remove(id);
    }
    internal sealed class BackgroundRoutes : INodeBackgroundAvailability
    {
        public HashSet<Guid> Nodes { get; } = [];
        public Task<bool> HasRouteAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Nodes.Contains(id));
    }
    internal sealed class NativeDelivery : INodeLiveNotifications, INodePushNotifications
    {
        public List<(Guid NodeId, NodeNotificationCommand Command)> Commands { get; } = [];
        public Queue<string> Results { get; } = [];
        public bool ThrowAfterSend { get; set; }
        public Action<Guid>? AfterSend { get; set; }
        private string Send(Guid id, NodeNotificationCommand command, string fallback)
        {
            Commands.Add((id, command));
            AfterSend?.Invoke(id);
            if (ThrowAfterSend) throw new IOException("fixture lost response");
            return Results.Count > 0 ? Results.Dequeue() : fallback;
        }
        Task<NodeLiveNotificationResult> INodeLiveNotifications.SendAsync(Guid id, NodeNotificationCommand command, CancellationToken ct) =>
            Task.FromResult(new NodeLiveNotificationResult(Send(id, command, "success")));
        Task<string> INodePushNotifications.SendAsync(Guid id, NodeNotificationCommand command, CancellationToken ct) => Task.FromResult(Send(id, command, "accepted"));
    }
    internal sealed class ResolverHook(INodeTargetResolver inner) : INodeTargetResolver
    {
        public Func<Task>? BeforeReturn { get; set; }
        public Task<NodeTargetResult> ResolveAsync(Guid actor, NodeTargetRequest request, CancellationToken ct = default) => inner.ResolveAsync(actor, request, ct);
        public async Task<NodeTargetResult> ResolveForDeliveryAsync(NodeTargetRequest request, CancellationToken ct = default)
        {
            var result = await inner.ResolveForDeliveryAsync(request, ct);
            if (BeforeReturn is not null) await BeforeReturn();
            return result;
        }
    }
    private sealed class Fixture : IDisposable
    {
        public Guid Conversation { get; } = Guid.NewGuid();
        public string Due => "2026-09-27T11:00:00-03:00";
        public TestClock Clock { get; } = new();
        public LiveConnections Live { get; } = new();
        public BackgroundRoutes Background { get; } = new();
        public NativeDelivery Native { get; } = new();
        public DbContextOptions<AegisDbContext> DbOptions { get; } = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        public AegisDbContext Db { get; }
        public AegisMetrics Metrics { get; } = new();
        public ReminderStore Store { get; }
        public ReminderService Service { get; }
        public ReminderProcessor Processor { get; }
        public ResolverHook Resolver { get; }
        public Fixture()
        {
            Db = new(DbOptions); Store = new ReminderStore(Db); Service = new ReminderService(Store, Clock, Metrics);
            var registry = new NodeRegistry(Db, Clock, Live, Background);
            Resolver = new(new NodeTargetResolver(registry, Live, Background));
            Processor = new(Db, Store, Resolver, new NodeNotificationDispatcher(registry, Resolver, Live, Native, Native, Background, Clock), Clock, Metrics);
        }
        public ReminderProcessor CreateProcessor(AegisDbContext db, bool useRegistry = false)
        {
            var registry = new NodeRegistry(db, Clock, Live, Background); var resolver = new NodeTargetResolver(registry, Live, Background);
            return new(db, new(db), resolver, new NodeNotificationDispatcher(registry, resolver, Live, Native, Native, Background, Clock), Clock, Metrics, useRegistry ? registry : null);
        }
        public AegisNode AddNode(NodePlatform platform = NodePlatform.Windows, bool online = true, int priority = 0)
        {
            var node = new AegisNode(Guid.NewGuid(), "fixture", platform, "0.7.0-unstable.11", 1, Clock.GetUtcNow());
            node.SetTargetPriority(priority, Clock.GetUtcNow()); Db.Nodes.Add(node);
            Db.NodeCapabilities.Add(new(node.Id, "notification.show", 1));
            if (online) Live.Nodes[node.Id] = [new("notification.show", 1)];
            return node;
        }
        public async Task<Reminder> Create() { if (!Db.Nodes.Any() && !Db.Nodes.Local.Any()) AddNode(); await Db.SaveChangesAsync(); var reminder = await Service.CreateAsync(Conversation, "ração", Due, default); reminder.SetDeliveryPolicy("bestAvailable"); await Db.SaveChangesAsync(); return reminder; }
        public void Dispose() { Db.Dispose(); Metrics.Dispose(); }
    }
}
