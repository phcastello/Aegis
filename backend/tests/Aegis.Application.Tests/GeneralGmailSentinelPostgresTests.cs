using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aegis.Application.Google;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Email;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class GeneralGmailSentinelPostgresTests
{
    private const string GmailUrl = "https://mail.google.com/mail/#all/entrega-seminario";
    private const string DeadlineChange = "Seu prazo de entrega mudou de segunda às 18h para quarta às 20h.";
    private const string BeforeGeneralGmail = "20261130013109_AddSentinelInfrastructure";

    [NodePostgresTests.PostgresFact]
    public Task AlreadyConnectedGmailWaitsForOptInAndReactivationKeepsTheSameWatcherAndConversation() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            await ConnectGmailAsync(create, clock);
            await using (var upgrade = create())
                await upgrade.Database.MigrateAsync();
            Assert.False(await RunAsync(create, source, evaluator, clock));
            Assert.Empty(source.ReadCursors);
            await using (var initial = create())
                Assert.Empty(await Service(initial, source, clock).ListAsync(default));

            var concurrent = await Task.WhenAll(EnableAsync(create, source, clock), EnableAsync(create, source, clock));
            var first = concurrent[0];
            Assert.Equal(first.Id, concurrent[1].Id);
            var initialReads = source.ReadCursors.ToArray();
            Assert.InRange(initialReads.Length, 1, 2);
            Assert.All(initialReads, cursor => Assert.Null(cursor));
            var repeated = await EnableAsync(create, source, clock);
            Assert.Equal(first.Id, repeated.Id);
            Assert.True(first.IsGeneral);
            Assert.Equal(new[] { "gmail" }, first.Sources);
            Assert.Equal("active", first.State);
            Assert.Null(first.EndsAt);
            Assert.Equal(initialReads, source.ReadCursors);

            Guid conversationId;
            await using (var enabled = create())
            {
                var stored = Assert.Single(await enabled.Sentinels.ToArrayAsync());
                conversationId = Assert.Single(await enabled.Conversations.ToArrayAsync()).Id;
                Assert.Equal(conversationId, stored.ConversationId);
            }

            source.OnRead("initial", "after-receipt", Observation("receipt", clock, "Recebido."));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var existing = Assert.Single(await HistoryAsync(create, source, clock, first.Id));
            Assert.Equal("routine_reply", existing.Reason);

            await using (var pause = create())
            {
                var paused = await Service(pause, source, clock).UpdateAsync(first.Id, null, null, null, "paused", default);
                Assert.Equal("paused", paused.State);
                Assert.Null(paused.NextRunAt);
            }
            clock.Advance(TimeSpan.FromDays(1));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            source.Baseline = new SentinelSourceBatch("fresh", [Observation("while-paused", clock, DeadlineChange)]);

            var again = await EnableAsync(create, source, clock);
            Assert.Equal(first.Id, again.Id);
            Assert.Equal("active", again.State);
            await using (var resumed = create())
            {
                Assert.Equal(conversationId, Assert.Single(await resumed.Conversations.ToArrayAsync()).Id);
                Assert.Equal(conversationId, Assert.Single(await resumed.Sentinels.ToArrayAsync()).ConversationId);
                var checkpoint = Assert.Single(await resumed.SentinelSourceStates.ToArrayAsync());
                Assert.Equal("fresh", checkpoint.Cursor);
                Assert.Equal(clock.GetUtcNow(), checkpoint.LastSyncedAt);
                Assert.Empty(await resumed.ChatMessages.ToArrayAsync());
            }
            Assert.Equal(existing, Assert.Single(await HistoryAsync(create, source, clock, first.Id)));
            Assert.Equal(initialReads.Concat(new string?[] { "initial", null }), source.ReadCursors);
            Assert.Empty(model.Requests);
        }, BeforeGeneralGmail);

    [NodePostgresTests.PostgresFact]
    public Task GmailReconnectUsesFreshBaselineAndDisconnectRollsBackIfTheSourceResetFails() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var protection = new EphemeralDataProtectionProvider();
            using var http = new HttpClient(new GoogleOAuthFixture());
            GmailConnectionService Connection(AegisDbContext db) => new(db, http,
                Options.Create(new GmailOptions
                {
                    ClientId = "fixture-client",
                    ClientSecret = "fixture-secret",
                    RedirectUri = "https://api.example.test/api/email/oauth/callback",
                    PublicAppUrl = "https://app.example.test"
                }),
                new EmailTokenProtector(protection), protection);

            async Task ReconnectAsync()
            {
                await using var db = create();
                var connection = Connection(db);
                var url = new Uri((await connection.CreateAuthorizationUrlAsync()).AuthorizationUrl);
                await connection.HandleOAuthCallbackAsync("fixture-code", QueryHelpers.ParseQuery(url.Query)["state"].ToString());
                Assert.True((await connection.GetStatusAsync()).IsConnected);
            }

            await ConnectGmailAsync(create, clock);
            var general = await EnableAsync(create, source, clock);
            source.OnRead("initial", "before-disconnect", Observation("receipt", clock, "Recebido."));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var lease = Guid.NewGuid();
            await using (var seed = create())
            {
                var watcher = await seed.Sentinels.SingleAsync();
                watcher.LeaseToken = lease;
                watcher.LeaseUntil = clock.GetUtcNow().AddMinutes(3);
                await seed.SaveChangesAsync();
                await seed.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE sentinel_source_states ADD CONSTRAINT gmail_reset_fixture_reject CHECK ("Cursor" IS NOT NULL)
                    """);
            }

            await using (var rejected = create())
                await Assert.ThrowsAsync<DbUpdateException>(() => Connection(rejected).DisconnectAsync());
            await using (var restored = create())
            {
                Assert.True((await Connection(restored).GetStatusAsync()).IsConnected);
                Assert.Equal("before-disconnect", (await restored.SentinelSourceStates.SingleAsync()).Cursor);
                Assert.Equal(lease, (await restored.Sentinels.SingleAsync()).LeaseToken);
                await restored.Database.ExecuteSqlRawAsync(
                    "ALTER TABLE sentinel_source_states DROP CONSTRAINT gmail_reset_fixture_reject");
            }

            await using (var disconnect = create())
                await Connection(disconnect).DisconnectAsync();
            await using (var disconnected = create())
            {
                Assert.False((await Connection(disconnected).GetStatusAsync()).IsConnected);
                var checkpoint = await disconnected.SentinelSourceStates.SingleAsync();
                Assert.Null(checkpoint.Cursor);
                Assert.Null(checkpoint.LastSyncedAt);
                var watcher = await disconnected.Sentinels.SingleAsync();
                Assert.Null(watcher.LeaseToken);
                Assert.Null(watcher.LeaseUntil);
            }

            await ReconnectAsync();
            await using (var connected = create())
            {
                Assert.Null((await connected.SentinelSourceStates.SingleAsync()).Cursor);
                clock.Set((await connected.Sentinels.SingleAsync()).NextRunAt);
            }
            source.Baseline = new SentinelSourceBatch("after-reconnect", []);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(new string?[] { null, "initial", null }, source.ReadCursors);
            Assert.Equal("routine_reply", Assert.Single(await HistoryAsync(create, source, clock, general.Id)).Reason);

            await using (var pause = create())
                await Service(pause, source, clock).UpdateAsync(general.Id, null, null, null, "paused", default);
            await using (var disconnect = create())
                await Connection(disconnect).DisconnectAsync();
            await ReconnectAsync();
            await using var final = create();
            Assert.Equal("paused", (await final.Sentinels.SingleAsync()).Status);
            Assert.Equal("after-reconnect", (await final.SentinelSourceStates.SingleAsync()).Cursor);
            Assert.False(await RunAsync(create, source, evaluator, clock));
            Assert.Empty(await final.ChatMessages.ToArrayAsync());
            Assert.Empty(model.Requests);
        });

    [NodePostgresTests.PostgresFact]
    public Task GeneralGmailNoticesAnUnregisteredDeadlineChangeAndKeepsRoutineRepliesSilent() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            await ConnectGmailAsync(create, clock);
            var general = await EnableAsync(create, source, clock);
            var update = Observation("change", clock, DeadlineChange);
            source.OnRead("initial", "after-change", Observation("reply", clock, "Recebido, obrigado."), update, update);
            model.Enqueue(NotifyDeadline());

            Assert.True(await RunAsync(create, source, evaluator, clock));
            var history = await HistoryAsync(create, source, clock, general.Id);
            Assert.Equal(2, history.Count);
            var silent = Assert.Single(history, item => item.Reason == "routine_reply");
            Assert.Equal("silent", silent.Outcome);
            Assert.Null(silent.MessageId);
            var notice = Assert.Single(history, item => item.Outcome == "notified");
            Assert.Equal("material_change", notice.Reason);
            Assert.Equal(GmailUrl, notice.ReferenceUrl);
            var request = Assert.Single(model.Requests);
            using var input = JsonDocument.Parse(request.Request.InputItems![1].GetProperty("content").GetString()!);
            Assert.Equal(JsonValueKind.Null, input.RootElement.GetProperty("objective").ValueKind);
            Assert.Equal("Entrega do seminário", input.RootElement.GetProperty("observation").GetProperty("subject").GetString());

            clock.Advance(TimeSpan.FromMinutes(general.IntervalMinutes));
            source.OnRead("after-change", "after-replay", update);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Single(model.Requests);

            await using var db = create();
            var stored = Assert.Single(await db.Sentinels.ToArrayAsync());
            Assert.True(stored.IsGeneral);
            Assert.Equal(general.Id, stored.Id);
            Assert.Equal("after-replay", (await db.SentinelSourceStates.SingleAsync()).Cursor);
            var message = Assert.Single(await db.ChatMessages.ToArrayAsync());
            Assert.Equal(notice.MessageId, message.Id);
            Assert.True(message.IsProactive);
            Assert.Equal(stored.ConversationId, message.ConversationId);
            Assert.Contains(GmailUrl, message.Content, StringComparison.Ordinal);
            Assert.Equal(message.Id, (await db.Set<ProactiveNotification>().SingleAsync()).MessageId);
            Assert.Equal(2, await db.SentinelDecisions.CountAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task AGeneralAndSpecificSentinelDeliverAnOverlappingGmailMessageOnce() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            await ConnectGmailAsync(create, clock);
            var general = await EnableAsync(create, source, clock);
            var scoped = await CreateSpecificAsync(create, source, clock);
            source.OnRead("initial", "after-change", Observation("shared", clock, DeadlineChange));
            model.Enqueue(NotifyDeadline());

            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            Assert.Single(model.Requests);
            var notified = Assert.Single(await HistoryAsync(create, source, clock, scoped.Id));
            var skipped = Assert.Single(await HistoryAsync(create, source, clock, general.Id));
            Assert.Equal("notified", notified.Outcome);
            Assert.Equal("silent", skipped.Outcome);
            Assert.Equal("already_communicated", skipped.Reason);
            Assert.Null(skipped.MessageId);
            await using var db = create();
            Assert.Equal(notified.MessageId, (await db.ChatMessages.SingleAsync()).Id);
            Assert.Single(await db.Set<ProactiveNotification>().ToArrayAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task SpecificSentinelStopsAtTheRequestedEndEvenIfItHasNeverPolled() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var endsAt = clock.GetUtcNow().AddMinutes(2);
            var scoped = await CreateSpecificAsync(create, source, clock, endsAt);
            Assert.Equal(endsAt, scoped.EndsAt);

            clock.Advance(TimeSpan.FromMinutes(2));

            Assert.False(await RunAsync(create, source, evaluator, clock));
            await using var db = create();
            var expired = Assert.Single(await Service(db, source, clock).ListAsync(default));
            Assert.Equal("expired", expired.State);
            Assert.Equal(endsAt, expired.EndsAt);
            Assert.Null(expired.NextRunAt);
            Assert.Equal(new string?[] { null }, source.ReadCursors);
            Assert.Empty(await Service(db, source, clock).HistoryAsync(scoped.Id, 20, default));
        });

    private static async Task ConnectGmailAsync(Func<AegisDbContext> create, TestClock clock)
    {
        await using var db = create();
        db.EmailAccountConnections.Add(new EmailAccountConnection(EmailAccountConnection.GmailProvider, "owner@example.test",
            "fixture-access", "fixture-refresh", clock.GetUtcNow().AddHours(1), GoogleScopes.Gmail));
        await db.SaveChangesAsync();
    }

    private static SentinelService Service(AegisDbContext db, ScriptedGmail source, TestClock clock) =>
        new(db, new ReminderInterventionStore(db, clock), [source], clock);

    private static async Task<SentinelView> EnableAsync(Func<AegisDbContext> create, ScriptedGmail source, TestClock clock)
    {
        await using var db = create();
        return await Service(db, source, clock).EnableGeneralGmailAsync(default);
    }

    private static async Task<SentinelView> CreateSpecificAsync(Func<AegisDbContext> create, ScriptedGmail source,
        TestClock clock, DateTimeOffset? endsAt = null)
    {
        await using var db = create();
        var conversation = new Conversation("Seminário");
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return await Service(db, source, clock).CreateAsync(conversation.Id, "Avise se o prazo do seminário mudar.",
            ["gmail"], null, default, endsAt);
    }

    private static async Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(Func<AegisDbContext> create,
        ScriptedGmail source, TestClock clock, Guid id)
    {
        await using var db = create();
        return await Service(db, source, clock).HistoryAsync(id, 20, default);
    }

    private static async Task<bool> RunAsync(Func<AegisDbContext> create, ScriptedGmail source,
        ISentinelEvaluator evaluator, TestClock clock)
    {
        await using var db = create();
        return await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [source], evaluator, clock)
            .ProcessNextAsync(default);
    }

    private static SentinelObservation Observation(string id, TestClock clock, string text) =>
        new(id, "entrega-seminario", clock.GetUtcNow(), "Entrega do seminário", "faculty@example.test", text, false, GmailUrl);

    private static string NotifyDeadline() => JsonSerializer.Serialize(new
    {
        outcome = "notify", reason = "material_change", factKey = "prazo-seminario", materialKey = "quarta-as-20h",
        completion = "pending", summary = DeadlineChange, quote = DeadlineChange, impactBasis = "direct_action",
    });

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Set(DateTimeOffset value) => now = value;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class GoogleOAuthFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = (request.Method, request.RequestUri?.AbsoluteUri) switch
            {
                (HttpMethod method, "https://oauth2.googleapis.com/token") when method == HttpMethod.Post =>
                    JsonContent.Create(new
                    {
                        access_token = "renewed-fixture-access", refresh_token = "renewed-fixture-refresh",
                        expires_in = 3600, scope = GoogleScopes.Gmail
                    }),
                (HttpMethod method, "https://gmail.googleapis.com/gmail/v1/users/me/profile") when method == HttpMethod.Get =>
                    JsonContent.Create(new { emailAddress = "owner@example.test" }),
                _ => throw new InvalidOperationException("Unexpected OAuth fixture request.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class ScriptedGmail : ISentinelSource
    {
        private readonly Dictionary<string, SentinelSourceBatch> batches = new(StringComparer.Ordinal);
        public string Kind => "gmail";
        public SentinelSourceBatch Baseline { get; set; } = new("initial", []);
        public ConcurrentQueue<string?> ReadCursors { get; } = new();

        public void OnRead(string from, string to, params SentinelObservation[] observations) =>
            batches.Add(from, new(to, observations));

        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct)
        {
            ReadCursors.Enqueue(cursor);
            return Task.FromResult(cursor is null ? Baseline : batches[cursor]);
        }

        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
            throw new NotSupportedException();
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
