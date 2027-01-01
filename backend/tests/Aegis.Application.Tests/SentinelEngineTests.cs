// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Email;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class SentinelEngineTests
{
    private const string Objective = "Avise sobre mudanças no prazo de entrega de Cálculo.";
    private const string Thread = "calculo";
    private const string GmailUrl = "https://mail.google.com/mail/u/0/#all/calculo";
    private const string FirstDeadline = "A entrega será na segunda às 18h.";
    private const string SecondDeadline = "A entrega passou para quarta às 20h.";

    [NodePostgresTests.PostgresFact]
    public Task GeneralGmailMigrationPreservesExistingScopedWatchAndHistory() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            await using var db = create();
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO sentinels ("Id","Objective","IntervalMinutes","Status","CreatedAt","UpdatedAt","NextRunAt","Revision")
                VALUES ('00000000-0000-0000-0000-000000000001','fixture scoped',5,'paused',
                    '2026-11-29 12:00+00','2026-11-29 12:00+00','2026-11-29 12:05+00',4);
                INSERT INTO sentinel_source_states ("SentinelId","Kind","Cursor","LastSyncedAt")
                VALUES ('00000000-0000-0000-0000-000000000001','gmail','fixture_cursor','2026-11-29 12:01+00');
                INSERT INTO sentinel_decisions ("Id","SentinelId","SourceKind","ObservationId","ThreadKey","ObservedAt","DecidedAt","Outcome","Completion","Reason")
                VALUES ('00000000-0000-0000-0000-000000000002','00000000-0000-0000-0000-000000000001',
                    'gmail','fixture-observation','fixture-thread','2026-11-29 12:01+00','2026-11-29 12:02+00','silent','unknown','routine_reply');
                """);

            await db.Database.MigrateAsync();
            await db.Database.MigrateAsync();
            var watcher = await db.Sentinels.SingleAsync();
            Assert.False(watcher.IsGeneral);
            Assert.Null(watcher.EndsAt);
            Assert.Equal("paused", watcher.Status);
            Assert.Equal("fixture scoped", watcher.Objective);
            Assert.Equal(4, watcher.Revision);
            Assert.Equal("fixture_cursor", (await db.SentinelSourceStates.SingleAsync()).Cursor);
            var decision = await db.SentinelDecisions.SingleAsync();
            Assert.Equal("fixture-observation", decision.ObservationId);
            Assert.Equal("silent", decision.Outcome);
            Assert.Equal("routine_reply", decision.Reason);
            Assert.Null(decision.RecheckedObservationId);

            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlRawAsync("""
                UPDATE sentinels SET "Status" = 'active', "EndsAt" = '2026-11-30 12:00+00';
                """));
            Assert.Equal("ck_sentinels_legacy_active", error.ConstraintName);
        }, "20261130013109_AddSentinelInfrastructure");

    [NodePostgresTests.PostgresFact]
    public Task AnOlderObservationOfTheSameFactArrivingLateIsSilentAsStaleEvidence() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);

            var observedAt = clock.GetUtcNow();
            source.Enqueue("baseline", "after-new", Observation("new", observedAt, SecondDeadline));
            model.Enqueue(Notify("prazo-quarta-20h", SecondDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            // The message with the superseded deadline is read only now, but it was observed before the notified one.
            clock.Advance(TimeSpan.FromMinutes(10));
            source.Enqueue("after-new", "after-old", Observation("late-old", observedAt.AddMinutes(-30), FirstDeadline));
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            var history = await HistoryAsync(create, source, clock, sentinel.Id);
            Assert.Equal(2, history.Count);
            Assert.Single(history, item => item.Outcome == "notified");
            var late = Assert.Single(history, item => item.Outcome == "silent");
            Assert.Equal("stale_evidence", late.Reason);
            Assert.Null(late.MessageId);
        });

    [NodePostgresTests.PostgresFact]
    public Task GmailDeadlineNotifiesOnceKeepsRoutineRepliesSilentAndNotifiesMaterialChange() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);
            Assert.Empty(await HistoryAsync(create, source, clock, sentinel.Id));
            Assert.Empty(model.Requests);

            var original = Observation("notice-1", clock.GetUtcNow(), FirstDeadline);
            source.Enqueue("baseline", "after-first", original, original);
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            var first = Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id));
            Assert.Equal("notified", first.Outcome);
            Assert.Equal("pending", first.Completion);
            Assert.Equal(false, first.IsRead);
            Assert.Null(first.AcknowledgedAt);
            Assert.Equal(GmailUrl, first.ReferenceUrl);
            await AssertDeliveryAsync(create, sentinel.Id, "after-first", first);

            clock.Advance(TimeSpan.FromMinutes(1));
            await using (var fresh = create())
            {
                var ack = await Service(fresh, source, clock).AcknowledgeAsync(sentinel.Id, first.Id, default);
                Assert.Equal(clock.GetUtcNow(), ack.AcknowledgedAt);
                Assert.Equal(false, ack.IsRead);
                Assert.Equal("pending", ack.Completion);
            }
            var acknowledgedAt = clock.GetUtcNow();

            clock.Advance(TimeSpan.FromMinutes(9));
            var replies = new[] { "Recebido.", "Ciente!", "Obrigada." };
            var readState = original with
            {
                Id = "notice-1-read", ObservedAt = clock.GetUtcNow(), IsRead = true, IsStateOnly = true,
            };
            var repeatedDeadline = Observation("notice-repeat", clock.GetUtcNow().AddSeconds(4), FirstDeadline);
            source.Enqueue("after-first", "after-replies", new[] { original, readState, repeatedDeadline }
                .Concat(replies.Select((reply, index) =>
                    Observation($"reply-{index}", clock.GetUtcNow().AddSeconds(index), reply, read: true))).ToArray());
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(2, model.Requests.Count);
            var afterReplies = await HistoryAsync(create, source, clock, sentinel.Id);
            Assert.Equal(6, afterReplies.Count);
            Assert.Equal(3, afterReplies.Count(item => item.Outcome == "silent" && item.Reason == "routine_reply"));
            Assert.Single(afterReplies, item => item.Outcome == "silent" && item.Reason == "read_state");
            Assert.Single(afterReplies, item => item.Outcome == "silent" && item.Reason == "duplicate_material");
            Assert.All(afterReplies.Where(item => item.Outcome == "silent"), item => Assert.Null(item.MessageId));
            var originalAfterReplies = Assert.Single(afterReplies, item => item.Id == first.Id);
            Assert.Equal(acknowledgedAt, originalAfterReplies.AcknowledgedAt);
            Assert.Equal("pending", originalAfterReplies.Completion);
            await AssertDeliveryAsync(create, sentinel.Id, "after-replies", first);

            clock.Advance(TimeSpan.FromMinutes(10));
            source.Enqueue("after-replies", "after-change", Observation("notice-2", clock.GetUtcNow(), SecondDeadline, read: true));
            model.Enqueue(Notify("prazo-quarta-20h", SecondDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(3, model.Requests.Count);
            using var input = JsonDocument.Parse(model.Requests[2].Request.InputItems![1].GetProperty("content").GetString()!);
            Assert.Contains(input.RootElement.GetProperty("history").EnumerateArray(), prior =>
                prior.GetProperty("factKey").GetString() == "entrega-calculo" &&
                prior.GetProperty("materialKey").GetString() == "prazo-segunda-18h");

            var history = await HistoryAsync(create, source, clock, sentinel.Id);
            var second = Assert.Single(history, item => item.Outcome == "notified" && item.Id != first.Id);
            Assert.Equal(7, history.Count);
            Assert.Equal(true, second.IsRead);
            Assert.Equal("pending", second.Completion);
            Assert.Null(second.AcknowledgedAt);
            await AssertDeliveryAsync(create, sentinel.Id, "after-change", first, second);
            Assert.Equal(new string?[] { null, "baseline", "after-first", "after-replies" }, source.ReadCursors);
        });

    [NodePostgresTests.PostgresFact]
    public Task RejectedOutboxWriteRollsBackTheCursorDecisionAndMessageAndExpiredLeaseAllowsRetry() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline");
            var sentinel = await CreateAsync(create, source, clock);
            var observation = Observation("notice-1", clock.GetUtcNow(), FirstDeadline);
            var baselineTime = clock.GetUtcNow();
            source.Enqueue("baseline", "after-first", observation);
            source.Enqueue("baseline", "after-first", observation);
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            await using (var db = create())
                await db.Database.ExecuteSqlRawAsync(
                    "ALTER TABLE proactive_notifications ADD CONSTRAINT sentinel_fixture_reject CHECK (false)");

            await Assert.ThrowsAsync<DbUpdateException>(() => RunAsync(create, source, evaluator, clock));
            await using (var db = create())
            {
                Assert.Empty(await db.SentinelDecisions.ToArrayAsync());
                Assert.Empty(await db.ChatMessages.ToArrayAsync());
                Assert.Empty(await db.Set<ProactiveNotification>().ToArrayAsync());
                var checkpoint = await db.SentinelSourceStates.SingleAsync();
                Assert.Equal("baseline", checkpoint.Cursor);
                Assert.Equal(baselineTime, checkpoint.LastSyncedAt);
                Assert.NotNull((await db.Sentinels.SingleAsync()).LeaseToken);
                await db.Database.ExecuteSqlRawAsync(
                    "ALTER TABLE proactive_notifications DROP CONSTRAINT sentinel_fixture_reject");
            }

            Assert.False(await RunAsync(create, source, evaluator, clock));
            clock.Advance(TimeSpan.FromMinutes(4));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var first = Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id));
            Assert.Equal("notified", first.Outcome);
            await AssertDeliveryAsync(create, sentinel.Id, "after-first", first);
            await using var final = create();
            var resumed = await final.Sentinels.SingleAsync();
            Assert.Null(resumed.LeaseToken);
            Assert.Null(resumed.LeaseUntil);
            Assert.Equal(clock.GetUtcNow(), (await final.SentinelSourceStates.SingleAsync()).LastSyncedAt);
        });

    [NodePostgresTests.PostgresFact]
    public Task VolatileObservationNotifiesOnlyAfterFreshEvidenceAndKeepsThePollingCursor() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline");
            var sentinel = await CreateAsync(create, source, clock);
            var earlier = Observation("expected", clock.GetUtcNow(), "O prazo pode mudar.");
            source.Enqueue("baseline", "after-preview", earlier);
            model.Enqueue(Assessment("defer", "fresh_evidence_needed", "em-revisao", recheckAt: clock.GetUtcNow().AddMinutes(3),
                expiresAt: clock.GetUtcNow().AddMinutes(8)));

            Assert.True(await RunAsync(create, source, evaluator, clock));
            var deferred = Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id));
            Assert.Equal("deferred", deferred.Outcome);
            Assert.Null(deferred.MessageId);
            Assert.Equal(clock.GetUtcNow().AddMinutes(3), deferred.RecheckAt);
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            Assert.Empty(source.Rechecks);
            clock.Advance(TimeSpan.FromMinutes(1));
            source.Fresh = Observation("confirmed", clock.GetUtcNow(), SecondDeadline);
            model.Enqueue(Notify("prazo-quarta-20h", SecondDeadline));

            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(earlier with { Text = "" }, Assert.Single(source.Rechecks));
            var history = await HistoryAsync(create, source, clock, sentinel.Id);
            var notice = Assert.Single(history, item => item.Outcome == "notified");
            var rechecked = Assert.Single(history, item => item.Id == deferred.Id);
            Assert.Equal("rechecked", rechecked.Outcome);
            Assert.Null(rechecked.RecheckAt);
            await AssertDeliveryAsync(create, sentinel.Id, "after-preview", notice);
            Assert.Equal(new string?[] { null, "baseline" }, source.ReadCursors);

            clock.Advance(TimeSpan.FromMinutes(7));
            source.Enqueue("after-preview", "after-confirmation", source.Fresh!);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var replay = Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id),
                item => item.Reason == "already_communicated");
            Assert.Null(replay.MessageId);
            Assert.Equal(2, model.Requests.Count);
            await AssertDeliveryAsync(create, sentinel.Id, "after-confirmation", notice);
        });

    [NodePostgresTests.PostgresFact]
    public Task AnySourceCanAddAReconnectLinkToItsIncidentWithoutRepeatingIt() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource("tickets");
            var evaluator = new SentinelEvaluator(new TestModel());
            source.Enqueue(null, "baseline");
            var sentinel = await CreateAsync(create, source, clock);

            source.Failure = new("tickets_temporarily_unavailable");
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(3));
            source.Failure = new("tickets_login_required", new("Tickets"));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(3));
            source.Failure = new("tickets_login_required", new("Tickets", new Uri("javascript:alert(1)")));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(2, (await HistoryAsync(create, source, clock, sentinel.Id)).Count);

            const string link = "https://tickets.example.test/authorize?redirect=true";
            clock.Advance(TimeSpan.FromMinutes(3));
            source.Failure = new("tickets_missing_permissions", new("Tickets", new Uri(link)));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(3));
            source.Failure = new("tickets_login_required", new("Tickets", new Uri(link)));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            var history = await HistoryAsync(create, source, clock, sentinel.Id);
            Assert.Equal(3, history.Count);
            Assert.All(history, item => Assert.Equal("source_incident", item.Outcome));
            var withLink = Assert.Single(history, item => item.ReferenceUrl == link);
            var withoutLink = Assert.Single(history, item => item.Reason == "tickets_login_required");
            await using var db = create();
            var message = await db.ChatMessages.SingleAsync(item => item.Id == withLink.MessageId);
            Assert.Contains($"[Reconectar](<{link}>)", message.Content);
            var fallback = await db.ChatMessages.SingleAsync(item => item.Id == withoutLink.MessageId);
            Assert.Contains("Reconecte a conta", fallback.Content);
            Assert.DoesNotContain("[Reconectar]", fallback.Content);
            Assert.Equal(3, await db.Set<ProactiveNotification>().CountAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task MutedGmailSenderIsSilentAndNeverAssessed() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);

            // The default test sender is faculty@example.test; a mute must drop its mail before evaluation.
            await using (var setup = create())
            {
                await new GmailSenderRuleStore(setup).MuteAsync("faculty@example.test");
                await setup.SaveChangesAsync();
            }
            source.Enqueue("baseline", "after-muted", Observation("muted-1", clock.GetUtcNow(), FirstDeadline));
            var email = new SpamRecordingEmailService();
            await using (var db = create())
                Assert.True(await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [source], evaluator, clock,
                    email: email).ProcessNextAsync(default));

            Assert.Empty(email.SpamIds); // a mute silences only; it never moves mail to spam
            Assert.Empty(model.Requests);
            Assert.Empty(await HistoryAsync(create, source, clock, sentinel.Id));
        });

    [NodePostgresTests.PostgresFact]
    public Task BlockedGmailSenderIsMovedToSpamWithoutNotice() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var email = new SpamRecordingEmailService { FailWith = new InvalidOperationException("faculty@example.test blocked-1") };
            var logs = new LineLogger<SentinelProcessor>();
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);
            await using (var setup = create())
            {
                await new GmailSenderRuleStore(setup).SetModeAsync("faculty@example.test", GmailSenderRuleModes.Block);
                await setup.SaveChangesAsync();
            }
            source.Enqueue("baseline", "after-blocked", Observation("acct:blocked-1", clock.GetUtcNow(), FirstDeadline));
            await using (var db = create())
                Assert.True(await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [source], evaluator, clock,
                    log: logs, email: email).ProcessNextAsync(default));

            Assert.Equal(["blocked-1"], email.SpamIds);
            Assert.NotEmpty(logs.Lines);
            Assert.DoesNotContain(logs.Lines, l => l.Contains("example.test") || l.Contains("blocked-1"));
            Assert.Empty(model.Requests);
            Assert.Empty(await HistoryAsync(create, source, clock, sentinel.Id));
        });

    [NodePostgresTests.PostgresFact]
    public Task UnmutedGmailSenderNotifiesAgain() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);
            await using (var setup = create())
            {
                await new GmailSenderRuleStore(setup).MuteAsync("faculty@example.test");
                await setup.SaveChangesAsync();
            }
            source.Enqueue("baseline", "after-muted", Observation("acct:muted-1", clock.GetUtcNow(), FirstDeadline));
            await RunAsync(create, source, evaluator, clock);
            Assert.Empty(await HistoryAsync(create, source, clock, sentinel.Id));
            await using (var setup = create())
            {
                await new GmailSenderRuleStore(setup).RemoveAsync("faculty@example.test");
                await setup.SaveChangesAsync();
            }
            clock.Advance(TimeSpan.FromMinutes(10));
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            source.Enqueue("after-muted", "after-unmuted", Observation("acct:muted-2", clock.GetUtcNow(), FirstDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id));
        });

    [NodePostgresTests.PostgresFact]
    public Task SpamLabelOnNotifiedGmailMessageMutesItsSender() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);
            source.Enqueue("baseline", "after-notice", Observation("acct:notice-1", clock.GetUtcNow(), FirstDeadline));
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id));

            clock.Advance(TimeSpan.FromMinutes(10));
            source.EnqueueSpam("after-notice", "after-spam", ["notice-1"]);
            await RunAsync(create, source, evaluator, clock);
            await using (var check = create())
                Assert.Equal(GmailSenderRuleModes.Mute, await new GmailSenderRuleStore(check).GetModeAsync("faculty@example.test"));

            var requests = model.Requests.Count;
            clock.Advance(TimeSpan.FromMinutes(10));
            source.Enqueue("after-spam", "after-new",Observation("acct:notice-2", clock.GetUtcNow(), SecondDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(requests, model.Requests.Count);
            Assert.Single(await HistoryAsync(create, source, clock, sentinel.Id));
        });

    [NodePostgresTests.PostgresFact]
    public Task SpamBatchWithTwoNoticesFromOneSenderMakesOneRuleAndAdvancesCursor() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new TestSource();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            source.Enqueue(null, "baseline", Observation("old", clock.GetUtcNow().AddDays(-1), FirstDeadline));
            var sentinel = await CreateAsync(create, source, clock);
            source.Enqueue("baseline", "after-notices", Observation("acct:notice-1", clock.GetUtcNow(), FirstDeadline),
                Observation("acct:notice-2", clock.GetUtcNow(), SecondDeadline));
            model.Enqueue(Notify("prazo-segunda-18h", FirstDeadline));
            model.Enqueue(Notify("prazo-quarta-20h", SecondDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(10));
            source.EnqueueSpam("after-notices", "after-spam", ["notice-1", "notice-2"]);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            await using (var check = create())
            {
                Assert.Equal(GmailSenderRuleModes.Mute, await new GmailSenderRuleStore(check).GetModeAsync("faculty@example.test"));
                Assert.Equal(1, await check.GmailSenderRules.CountAsync());
            }

            // The cursor advanced past the spam batch, so the next poll reads the new message.
            clock.Advance(TimeSpan.FromMinutes(10));
            source.Enqueue("after-spam", "after-new", Observation("acct:notice-3", clock.GetUtcNow(), SecondDeadline));
            Assert.True(await RunAsync(create, source, evaluator, clock));
        });

    private static SentinelService Service(AegisDbContext db, TestSource source, TestClock clock) =>
        new(db, new ReminderInterventionStore(db, clock), [source], clock);

    private static async Task<SentinelView> CreateAsync(Func<AegisDbContext> create, TestSource source, TestClock clock)
    {
        await using var db = create();
        var conversation = new Conversation("Avisos da faculdade");
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return await Service(db, source, clock).CreateAsync(conversation.Id, Objective, [source.Kind], 10, default);
    }

    private static async Task<bool> RunAsync(Func<AegisDbContext> create, TestSource source, ISentinelEvaluator evaluator, TestClock clock)
    {
        await using var db = create();
        return await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [source], evaluator, clock)
            .ProcessNextAsync(default);
    }

    private static async Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(
        Func<AegisDbContext> create, TestSource source, TestClock clock, Guid id)
    {
        await using var db = create();
        return await Service(db, source, clock).HistoryAsync(id, 30, default);
    }

    private static async Task AssertDeliveryAsync(Func<AegisDbContext> create, Guid sentinelId, string cursor,
        params SentinelHistoryItem[] deliveries)
    {
        await using var db = create();
        var sentinel = await db.Sentinels.SingleAsync(s => s.Id == sentinelId);
        var primary = await db.Conversations.SingleAsync(c => c.IsPrimary && c.DeletedAt == null);
        Assert.NotEqual(sentinel.ConversationId, primary.Id);
        Assert.Equal(cursor, (await db.SentinelSourceStates.SingleAsync(s => s.SentinelId == sentinelId)).Cursor);
        var messages = await db.ChatMessages.OrderBy(message => message.ProactiveSequence).ToArrayAsync();
        var outbox = await db.Set<ProactiveNotification>().ToArrayAsync();
        Assert.Equal(deliveries.Select(item => item.MessageId), messages.Select(message => (Guid?)message.Id));
        Assert.Equal(messages.Select(message => message.Id).Order(), outbox.Select(item => item.MessageId).Order());
        Assert.All(messages, message =>
        {
            Assert.True(message.IsProactive);
            Assert.Equal(primary.Id, message.ConversationId);
            Assert.Contains($"[Abrir no Gmail]({GmailUrl})", message.Content);
            // The voice reads the summary only, without the link label.
            using var metadata = JsonDocument.Parse(message.MetadataJson!);
            var spoken = metadata.RootElement.GetProperty("speechText").GetString();
            Assert.Equal($"{spoken}\n\n[Abrir no Gmail]({GmailUrl})", message.Content);
        });
        Assert.All(outbox, item =>
        {
            Assert.Equal(primary.Id, item.ConversationId);
            Assert.Equal("pending", item.State);
        });
    }

    private static SentinelObservation Observation(string id, DateTimeOffset now, string text, bool read = false) =>
        new(id, Thread, now, "Entrega de Cálculo", "faculty@example.test", text, read, GmailUrl);

    private static string Notify(string materialKey, string evidence) =>
        Assessment("notify", "material_change", materialKey, evidence, evidence);

    private static string Assessment(string outcome, string reason, string materialKey, string? summary = null,
        string? quote = null, DateTimeOffset? recheckAt = null, DateTimeOffset? expiresAt = null) =>
        JsonSerializer.Serialize(new { outcome, reason, factKey = "entrega-calculo", materialKey,
            completion = "pending", summary, quote, recheckAt, expiresAt });

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 29, 16, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class TestSource(string kind = "gmail") : ISentinelSource
    {
        private readonly Queue<(string? Cursor, SentinelSourceBatch Batch)> batches = new();
        public string Kind => kind;
        public List<string?> ReadCursors { get; } = [];
        public List<SentinelObservation> Rechecks { get; } = [];
        public SentinelObservation? Fresh { get; set; }
        public SentinelSourceException? Failure { get; set; }

        public void Enqueue(string? from, string to, params SentinelObservation[] observations) =>
            batches.Enqueue((from, new(to, observations)));

        public void EnqueueSpam(string from, string to, IReadOnlyList<string> spamIds) =>
            batches.Enqueue((from, new(to, [], SpamMessageIds: spamIds)));

        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct)
        {
            ReadCursors.Add(cursor);
            if (Failure is not null) throw Failure;
            var expected = batches.Dequeue();
            Assert.Equal(expected.Cursor, cursor);
            return Task.FromResult(expected.Batch);
        }

        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct)
        {
            Rechecks.Add(prior);
            return Task.FromResult(Fresh);
        }
    }

    private sealed class TestModel : IAegisModelClient
    {
        private readonly Queue<string> responses = new();
        public List<ModelToolRequest> Requests { get; } = [];
        public void Enqueue(string value) => responses.Enqueue(value);

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new ModelToolResponse(responses.Dequeue(), "fixture", "fixture", ModelPurpose.Chat,
                [], [], null, null, new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
            ModelToolRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}

internal sealed class LineLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
{
    public List<string> Lines { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
        TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
}
