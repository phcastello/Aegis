// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
            var waiting = Assert.Single(history, item => item.Outcome == "queued");
            Assert.Null(waiting.MessageId);
            Assert.Equal("material_change", waiting.Reason);
            Assert.Equal(GmailUrl, waiting.ReferenceUrl);
            var request = Assert.Single(model.Requests);
            using var input = JsonDocument.Parse(request.Request.InputItems![1].GetProperty("content").GetString()!);
            Assert.Equal(JsonValueKind.Null, input.RootElement.GetProperty("objective").ValueKind);
            Assert.Equal("Entrega do seminário", input.RootElement.GetProperty("observation").GetProperty("subject").GetString());

            clock.Advance(TimeSpan.FromMinutes(general.IntervalMinutes));
            source.OnRead("after-change", "after-replay", update);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Single(model.Requests);

            clock.Advance(TimeSpan.FromMinutes(10));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var notice = Assert.Single(await HistoryAsync(create, source, clock, general.Id), item => item.Outcome == "notified");
            Assert.Equal(waiting.Id, notice.Id);
            Assert.Equal(waiting.DecidedAt, notice.DecidedAt);

            await using var db = create();
            var stored = Assert.Single(await db.Sentinels.ToArrayAsync());
            Assert.True(stored.IsGeneral);
            Assert.Equal(general.Id, stored.Id);
            Assert.Equal("after-replay", (await db.SentinelSourceStates.SingleAsync()).Cursor);
            var message = Assert.Single(await db.ChatMessages.ToArrayAsync());
            Assert.Equal(notice.MessageId, message.Id);
            Assert.True(message.IsProactive);
            Assert.Equal(stored.ConversationId, message.ConversationId);
            Assert.Equal($"{DeadlineChange}\n\n[Abrir no Gmail]({GmailUrl})", message.Content);
            Assert.Equal(DeadlineChange, SpeechText(message));
            Assert.Equal(new SentinelNotificationPreview("Gmail", DeadlineChange),
                SentinelNotificationPreview.ReadMetadata(message.MetadataJson));
            Assert.Equal(message.Id, (await db.Set<ProactiveNotification>().SingleAsync()).MessageId);
            Assert.Equal(2, await db.SentinelDecisions.CountAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task GeneralGmailBatchesAcrossPollsAndDeliversAnUrgentUpdateImmediately() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            const string first = "A entrega foi marcada para quinta.";
            const string latest = "A entrega passou para sexta às 18h.";
            const string separate = "O local da reunião mudou para a sala 4.";
            const string securityRisk = "Versões antigas do RemoteDesk permitem acesso não autorizado.";
            const string earlyRisk = "A manutenção do servidor foi agendada.";
            const string currentRisk = "O servidor está indisponível e exige correção agora.";
            const string last = "A data de renovação mudou para 20 de dezembro.";
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            var started = clock.GetUtcNow();
            var meeting = Observation("meeting", clock, separate) with
            {
                ThreadKey = "meeting", Url = "https://mail.google.com/mail/#all/reuniao",
            };
            var maintenance = Observation("maintenance", clock, earlyRisk) with
            {
                ThreadKey = "maintenance", Url = "https://mail.google.com/mail/#all/manutencao",
            };
            var advisory = Observation("security-advisory", clock, securityRisk) with
            {
                Subject = "Boletim crítico do RemoteDesk", Sender = "alerts@remotedesk.example", ThreadKey = "security-advisory",
            };
            var renewal = Observation("renewal", clock, last) with
            {
                ThreadKey = "renewal", Url = "https://mail.google.com/mail/#all/renovacao",
            };
            source.OnRead("initial", "first", Observation("original", clock, first) with { ObservedAt = started.AddSeconds(-1) },
                Observation("latest", clock, latest), maintenance);
            model.Enqueue(Notify(first, "deadline", "thu"));
            model.Enqueue(Notify(latest, "deadline", "fri"));
            model.Enqueue(Notify(earlyRisk, "maintenance", "schedule"));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(5));
            source.OnRead("first", "second", meeting with { ObservedAt = clock.GetUtcNow() },
                Observation("repeat", clock, latest) with { ObservedAt = clock.GetUtcNow().AddSeconds(1) },
                advisory with { ObservedAt = clock.GetUtcNow().AddSeconds(2) });
            model.Enqueue(Notify(separate, "meeting", "room4"));
            model.Enqueue(Notify(latest, "deadline", "fri"));
            model.Enqueue(JsonSerializer.Serialize(new
            {
                outcome = "notify", factKey = "remotedesk-advisory", materialKey = "older-versions",
                summary = "O boletim recomenda atualizar o programa se ele estiver instalado.",
                quote = securityRisk, impactBasis = "security_precaution", affectedService = "RemoteDesk",
            }));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(5));
            source.OnRead("second", "third", maintenance with
            {
                Id = "urgent",
                Text = currentRisk,
                ObservedAt = clock.GetUtcNow(),
            }, renewal with { ObservedAt = clock.GetUtcNow().AddSeconds(1) });
            model.Enqueue(Notify(currentRisk, "maintenance", "schedule", urgent: true));
            model.Enqueue(Notify(last, "renewal", "date20"));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var before = await HistoryAsync(create, source, clock, general.Id);
            var urgent = Assert.Single(before, item => item.Outcome == "notified");
            Assert.NotNull(urgent.MessageId);
            Assert.Equal(6, before.Count(item => item.Outcome == "queued"));
            Assert.Contains(before, item => item.Outcome == "queued" && item.Reason == "security_precaution");
            Assert.Single(before, item => item.Reason == "duplicate_material");

            clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            await using var db = create();
            var decisions = await db.SentinelDecisions.ToArrayAsync();
            Assert.All(decisions, decision => Assert.Null(decision.PendingSummary));
            Assert.Equal(started, Assert.Single(decisions, decision => decision.ObservationId == "latest").DecidedAt);
            Assert.Equal(started.AddMinutes(5), Assert.Single(decisions, decision => decision.ObservationId == "meeting").DecidedAt);
            Assert.Equal(started.AddMinutes(10), Assert.Single(decisions, decision => decision.ObservationId == "renewal").DecidedAt);
            var digest = Assert.Single(await db.ChatMessages.ToArrayAsync(), message => message.Id != urgent.MessageId);
            Assert.Equal(4, decisions.Count(decision => decision.MessageId == digest.Id));
            Assert.Contains(latest, digest.Content, StringComparison.Ordinal);
            Assert.Contains(separate, digest.Content, StringComparison.Ordinal);
            Assert.Contains(last, digest.Content, StringComparison.Ordinal);
            Assert.Contains("Confira se este aviso sobre RemoteDesk se aplica a você.", digest.Content, StringComparison.Ordinal);
            Assert.DoesNotContain(first, digest.Content, StringComparison.Ordinal);
            Assert.DoesNotContain(earlyRisk, digest.Content, StringComparison.Ordinal);
            Assert.DoesNotContain(currentRisk, digest.Content, StringComparison.Ordinal);
            // Without a merged text: one paragraph per notice with its link, no header and no count.
            const string precaution = "Confira se este aviso sobre RemoteDesk se aplica a você. " +
                "O boletim recomenda atualizar o programa se ele estiver instalado.";
            Assert.Equal(string.Join("\n\n",
                $"{latest}\n[Abrir no Gmail](<{GmailUrl}>)", $"{separate}\n[Abrir no Gmail](<{meeting.Url}>)",
                $"{precaution}\n[Abrir no Gmail](<{GmailUrl}>)", $"{last}\n[Abrir no Gmail](<{renewal.Url}>)"), digest.Content);
            var spoken = string.Join(' ', latest, separate, precaution, last);
            Assert.Equal(spoken, SpeechText(digest));
            Assert.Equal(new SentinelNotificationPreview("Gmail", spoken),
                SentinelNotificationPreview.ReadMetadata(digest.MetadataJson));
            // The immediate notice reads only its summary, not the link label.
            Assert.Equal(currentRisk, SpeechText(await db.ChatMessages.SingleAsync(message => message.Id == urgent.MessageId)));
            var older = Assert.Single(decisions, decision => decision.Reason == "newer_notice_in_digest");
            Assert.Equal("thu", older.MaterialKey);
            Assert.Equal("deadline", older.FactKey);
            Assert.Single(decisions, decision => decision.Reason == "newer_notice_delivered");
            Assert.Equal(2, await db.Set<ProactiveNotification>().CountAsync());
            Assert.Equal("third", (await db.SentinelSourceStates.SingleAsync()).Cursor);
            Assert.Equal(8, model.Requests.Count);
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
    public Task SpecificWatchCanDeliverAnObservationWhileItIsWaitingInTheGeneralDigest() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            source.OnRead("initial", "after-change", Observation("shared", clock, DeadlineChange));
            model.Enqueue(NotifyDeadline());
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal("queued", Assert.Single(await HistoryAsync(create, source, clock, general.Id)).Outcome);

            clock.Advance(TimeSpan.FromMinutes(1));
            var scoped = await CreateSpecificAsync(create, source, clock);
            model.Enqueue(NotifyDeadline());
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var specific = Assert.Single(await HistoryAsync(create, source, clock, scoped.Id));
            Assert.Equal("notified", specific.Outcome);

            clock.Advance(TimeSpan.FromMinutes(14));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var skipped = Assert.Single(await HistoryAsync(create, source, clock, general.Id));
            Assert.Equal("already_communicated", skipped.Reason);
            Assert.Null(skipped.MessageId);
            await using var db = create();
            Assert.Equal(specific.MessageId, (await db.ChatMessages.SingleAsync()).Id);
            Assert.Single(await db.Set<ProactiveNotification>().ToArrayAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task PausingTheGeneralWatchCancelsThePendingDigestAndResumesFromFreshBaseline() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            source.OnRead("initial", "after-change", Observation("pending", clock, DeadlineChange));
            model.Enqueue(NotifyDeadline());
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal("queued", Assert.Single(await HistoryAsync(create, source, clock, general.Id)).Outcome);

            await using (var pause = create())
                await Service(pause, source, clock).UpdateAsync(general.Id, null, null, null, "paused", default);
            clock.Advance(TimeSpan.FromMinutes(15));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            source.Baseline = new("fresh-baseline", []);
            source.OnRead("fresh-baseline", "after-resume");
            Assert.Equal(general.Id, (await EnableAsync(create, source, clock)).Id);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.False(await RunAsync(create, source, evaluator, clock));

            await using var db = create();
            var decision = await db.SentinelDecisions.SingleAsync();
            Assert.Equal("superseded", decision.Outcome);
            Assert.Null(decision.PendingSummary);
            Assert.Empty(await db.ChatMessages.ToArrayAsync());
            Assert.Empty(await db.Set<ProactiveNotification>().ToArrayAsync());
            Assert.Equal("after-resume", (await db.SentinelSourceStates.SingleAsync()).Cursor);
        });

    [NodePostgresTests.PostgresFact]
    public Task DigestOutboxFailureRollsBackAndOverflowRemainsEligibleForDelivery() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            var observations = Enumerable.Range(1, 65).Select(index =>
            {
                var key = $"note-{index}";
                var summary = $"O compromisso {index} teve o horário alterado.";
                model.Enqueue(Notify(summary, key, "new-time"));
                return Observation(key, clock, summary) with { ThreadKey = key, Url = $"https://mail.google.com/mail/#all/{key}" };
            }).ToArray();
            source.OnRead("initial", "committed-cursor", observations);
            Assert.True(await RunAsync(create, source, evaluator, clock));

            await using (var setup = create())
                await setup.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE proactive_notifications ADD CONSTRAINT reject_digest_outbox CHECK ("State" <> 'pending')
                    """);
            clock.Advance(TimeSpan.FromMinutes(15));
            await Assert.ThrowsAsync<DbUpdateException>(() => RunAsync(create, source, evaluator, clock));
            await using (var rolledBack = create())
            {
                Assert.Equal(65, await rolledBack.SentinelDecisions.CountAsync(d => d.PendingSummary != null));
                Assert.Empty(await rolledBack.ChatMessages.ToArrayAsync());
                Assert.Empty(await rolledBack.Set<ProactiveNotification>().ToArrayAsync());
                Assert.Equal("committed-cursor", (await rolledBack.SentinelSourceStates.SingleAsync()).Cursor);
                await rolledBack.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE proactive_notifications DROP CONSTRAINT reject_digest_outbox
                    """);
            }

            clock.Advance(TimeSpan.FromMinutes(3));
            var writer = new ScriptedWriter(_ => throw new InvalidOperationException("No message here has 2 to 16 notices."));
            Assert.True(await RunAsync(create, source, evaluator, clock, writer));
            Assert.Empty(writer.Calls);
            await using var finished = create();
            Assert.All(await finished.ChatMessages.ToArrayAsync(), message =>
            {
                // What does not fit in the speech stays in the chat. No count replaces it.
                Assert.StartsWith("O compromisso ", SpeechText(message));
                Assert.InRange(SpeechText(message)!.Length, 3, 400);
                Assert.DoesNotContain("atualizaç", message.Content + SpeechText(message));
            });
            var decisions = await finished.SentinelDecisions.Where(d => d.SentinelId == general.Id).ToArrayAsync();
            Assert.All(decisions, decision =>
            {
                Assert.Equal("notified", decision.Outcome);
                Assert.Null(decision.PendingSummary);
                Assert.NotNull(decision.MessageId);
            });
            Assert.Equal(new[] { 1, 64 }, decisions.GroupBy(d => d.MessageId).Select(g => g.Count()).Order().ToArray());
            Assert.Equal(2, await finished.Set<ProactiveNotification>().CountAsync());
            Assert.Equal(65, model.Requests.Count);
        });

    private static readonly string[] Repositories = ["abempet/docker", "abempet/site", "abempet/api", "abempet/app"];
    private const string MergedInvitations =
        "Você foi convidado para colaborar nos repositórios abempet/docker, abempet/site, abempet/api e abempet/app.";
    private static string Invitation(string name) => $"Você foi convidado para colaborar no repositório {name}.";
    private static string InvitationThread(string name) => "convite-" + name[(name.IndexOf('/') + 1)..];
    private static string InvitationUrl(string name) => "https://mail.google.com/mail/#all/" + InvitationThread(name);
    private static string OneParagraphPerNotice(IEnumerable<string> names) => string.Join("\n\n",
        names.Select(name => $"{Invitation(name)}\n[Abrir no Gmail](<{InvitationUrl(name)}>)"));
    private static Task<string?> MergedAnswer(IReadOnlyList<string> summaries) => Task.FromResult<string?>(
        SentinelDigestWriterTests.Answer(SentinelDigestWriterTests.Line([1, 2, 3, 4], MergedInvitations, Repositories)));

    // Four invitations in four threads wait in the digest. Returns the message published when the window ends.
    private static async Task<ChatMessage> DeliverInvitationsAsync(Func<AegisDbContext> create, ISentinelDigestWriter? writer)
    {
        var clock = new TestClock();
        var source = new ScriptedGmail();
        var model = new TestModel();
        var evaluator = new SentinelEvaluator(model);
        await EnableAsync(create, source, clock);
        source.OnRead("initial", "after-invitations", Repositories.Select((name, index) =>
        {
            model.Enqueue(Notify(Invitation(name), InvitationThread(name), "convite"));
            return Observation(InvitationThread(name), clock, Invitation(name)) with
            {
                ThreadKey = InvitationThread(name), Url = InvitationUrl(name), ObservedAt = clock.GetUtcNow().AddSeconds(index),
            };
        }).ToArray());
        Assert.True(await RunAsync(create, source, evaluator, clock, writer));
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.True(await RunAsync(create, source, evaluator, clock, writer));

        await using var db = create();
        var message = Assert.Single(await db.ChatMessages.ToArrayAsync());
        Assert.Equal(message.Id, (await db.Set<ProactiveNotification>().SingleAsync()).MessageId);
        Assert.Equal("Gmail", SentinelNotificationPreview.ReadMetadata(message.MetadataJson)!.Title);
        Assert.Equal(SpeechText(message), SentinelNotificationPreview.ReadMetadata(message.MetadataJson)!.Body);
        Assert.All(await db.SentinelDecisions.Where(d => d.MessageId == message.Id).ToArrayAsync(),
            decision => Assert.Equal("notified", decision.Outcome));
        Assert.DoesNotContain("atualizaç", message.Content + SpeechText(message));
        Assert.DoesNotContain("**", message.Content);
        Assert.DoesNotContain(message.Content + SpeechText(message), character => char.IsDigit(character));
        return message;
    }

    [NodePostgresTests.PostgresFact]
    public Task FourInvitationsBecomeOneSentenceNamingTheRepositoriesWithOneLinkEach() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var writer = new ScriptedWriter(MergedAnswer);

            var message = await DeliverInvitationsAsync(create, writer);

            Assert.Equal(Repositories.Select(Invitation), Assert.Single(writer.Calls));
            Assert.Equal(MergedInvitations + "\n" + string.Join(" · ",
                Repositories.Select(name => $"[{name}](<{InvitationUrl(name)}>)")), message.Content);
            Assert.Equal(MergedInvitations, SpeechText(message));
            await using var db = create();
            Assert.Equal(4, await db.SentinelDecisions.CountAsync(d => d.MessageId == message.Id && d.PendingSummary == null));
        });

    [NodePostgresTests.PostgresFact]
    public async Task WithoutAValidMergedTextEachInvitationKeepsItsOwnParagraphAndLink()
    {
        string?[] answers =
        [
            null,
            // An item is missing, the sentence names only two of the four, the text brings a count, the text brings a link.
            SentinelDigestWriterTests.Answer(SentinelDigestWriterTests.Line([1, 2, 3], MergedInvitations, Repositories[..3])),
            SentinelDigestWriterTests.Answer(SentinelDigestWriterTests.Line([1, 2, 3, 4],
                "Você foi convidado para colaborar nos repositórios abempet/docker e abempet/site.", Repositories)),
            SentinelDigestWriterTests.Answer(SentinelDigestWriterTests.Line([1, 2, 3, 4],
                "Você recebeu 4 convites para colaborar em repositórios da abempet.", Repositories)),
            SentinelDigestWriterTests.Answer(SentinelDigestWriterTests.Line([1, 2, 3, 4],
                MergedInvitations + " https://example.invalid", Repositories)),
        ];
        // The first run has no writer at all. The last one has a writer that fails in an unexpected way.
        ScriptedWriter?[] writers = [null, .. answers.Select(answer => new ScriptedWriter(_ => Task.FromResult(answer))),
            new ScriptedWriter(_ => throw new FormatException("synthetic"))];
        foreach (var writer in writers)
        {
            await NodePostgresTests.WithDatabase(async create =>
            {
                var message = await DeliverInvitationsAsync(create, writer);

                Assert.Equal(OneParagraphPerNotice(Repositories), message.Content);
                Assert.Equal(string.Join(' ', Repositories.Select(Invitation)), SpeechText(message));
                Assert.True(writer is null || writer.Calls.Count == 1);
            });
        }
    }

    [NodePostgresTests.PostgresFact]
    public Task AMergedTextWrittenForOtherItemsIsNotUsed() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            // One notice leaves the queue after the text was written and before the commit.
            var thread = InvitationThread(Repositories[3]);
            var writer = new ScriptedWriter(async summaries =>
            {
                await using var db = create();
                var gone = await db.SentinelDecisions.SingleAsync(d => d.ThreadKey == thread);
                gone.PendingSummary = null;
                gone.Outcome = "superseded";
                await db.SaveChangesAsync();
                return await MergedAnswer(summaries);
            });

            var message = await DeliverInvitationsAsync(create, writer);

            Assert.Single(writer.Calls);
            Assert.Equal(OneParagraphPerNotice(Repositories[..3]), message.Content);
            Assert.Equal(string.Join(' ', Repositories[..3].Select(Invitation)), SpeechText(message));
        });

    private const string PendingPayment = "O pagamento do seu ingresso do The Town está pendente.";
    private const string ConfirmedPayment = "Pagamento aprovado: seu ingresso do The Town está confirmado.";
    private static readonly object KnownTransient = new { knows = true, transient = true, loss = (string?)null };
    private static readonly object KnownResult = new { knows = true, transient = false, loss = (string?)null };

    [NodePostgresTests.PostgresFact]
    public Task PendingPaymentWaitsAndItsConfirmationInAnotherThreadEndsTheWaitWithoutAnyNotice() =>
        NodePostgresTests.WithDatabase(create => ConfirmationEndsTheWaitAsync(create, TimeSpan.FromMinutes(5)));

    [NodePostgresTests.PostgresFact]
    public Task ConfirmationReadInTheSamePollAsThePendingPaymentEndsTheWaitToo() =>
        NodePostgresTests.WithDatabase(create => ConfirmationEndsTheWaitAsync(create, null));

    [NodePostgresTests.PostgresFact]
    public Task ConfirmationStillUnreadWhenTheWaitEndsIsReadBeforeTheWaitIsJudged() =>
        NodePostgresTests.WithDatabase(create => ConfirmationEndsTheWaitAsync(create, TimeSpan.FromMinutes(30)));

    // nextPoll is when the confirmation is read. Null: in the same poll as the pending payment.
    private static async Task ConfirmationEndsTheWaitAsync(Func<AegisDbContext> create, TimeSpan? nextPoll)
    {
        var clock = new TestClock();
        var source = new ScriptedGmail();
        var model = new TestModel();
        var evaluator = new SentinelEvaluator(model);
        var general = await EnableAsync(create, source, clock);
        var started = clock.GetUtcNow();
        var pending = Payment("pending", "pagamento", clock, PendingPayment);
        var confirmed = Payment("confirmed", "confirmacao", clock, ConfirmedPayment) with { ObservedAt = started.AddMinutes(2) };
        model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
        model.Enqueue(Notify(ConfirmedPayment, "ingresso-the-town", "pagamento-aprovado", check: KnownResult));
        if (nextPoll is not { } delay)
        {
            source.OnRead("initial", "after-confirmation", pending, confirmed);
            Assert.True(await RunAsync(create, source, evaluator, clock));
        }
        else
        {
            source.OnRead("initial", "after-pending", pending);
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var waiting = Assert.Single(await HistoryAsync(create, source, clock, general.Id));
            Assert.Equal("deferred", waiting.Outcome);
            Assert.Equal("awaiting_follow_up", waiting.Reason);
            Assert.Equal(started.AddMinutes(30), waiting.RecheckAt);
            await using (var db = create())
                Assert.Empty(await db.ChatMessages.ToArrayAsync());

            clock.Advance(delay);
            source.OnRead("after-pending", "after-confirmation", confirmed);
            Assert.True(await RunAsync(create, source, evaluator, clock));
        }

        // The confirmation is judged knowing that another conversation waits for it.
        using (var input = JsonDocument.Parse(model.Requests[1].Request.InputItems![1].GetProperty("content").GetString()!))
        {
            var prior = Assert.Single(input.RootElement.GetProperty("history").EnumerateArray());
            Assert.Equal("pagamento", prior.GetProperty("threadKey").GetString());
            Assert.Equal("ingresso-the-town", prior.GetProperty("factKey").GetString());
            Assert.Equal("pending", prior.GetProperty("completion").GetString());
        }
        var history = await HistoryAsync(create, source, clock, general.Id);
        Assert.Equal(2, history.Count);
        var resolved = Assert.Single(history, item => item.Reason == "resolved_by_follow_up");
        Assert.Equal("rechecked", resolved.Outcome);
        Assert.Null(resolved.RecheckAt);
        var confirmation = Assert.Single(history, item => item.Id != resolved.Id);
        Assert.Equal("silent", confirmation.Outcome);
        Assert.Equal("already_known", confirmation.Reason);

        clock.Advance(TimeSpan.FromMinutes(45));
        source.OnRead("after-confirmation", "idle");
        Assert.True(await RunAsync(create, source, evaluator, clock));
        Assert.False(await RunAsync(create, source, evaluator, clock));
        Assert.Empty(source.Rechecks);
        Assert.Equal(2, model.Requests.Count);
        await using var final = create();
        Assert.All(await final.SentinelDecisions.ToArrayAsync(), decision => Assert.Null(decision.RecheckEvidence));
        Assert.Empty(await final.ChatMessages.ToArrayAsync());
        Assert.Empty(await final.Set<ProactiveNotification>().ToArrayAsync());
    }

    [NodePostgresTests.PostgresFact]
    public Task PendingPaymentWithoutAFollowUpIsRecheckedAfterThirtyMinutesAndThenDelivered() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            var pending = Payment("pending", "pagamento", clock, PendingPayment);
            source.OnRead("initial", "after-pending", pending);
            model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
            source.OnRead("after-pending", "idle");
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Empty(source.Rechecks);

            // Nothing new arrived: the source returns the same thread and the model is told the wait is over.
            clock.Advance(TimeSpan.FromSeconds(1));
            source.Current = pending;
            model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(pending with { Text = "" }, Assert.Single(source.Rechecks));
            var items = model.Requests[1].Request.InputItems!;
            Assert.Contains("A entrada traz recheck", items[0].GetProperty("content").GetString());
            using (var input = JsonDocument.Parse(items[1].GetProperty("content").GetString()!))
                Assert.Equal(30, input.RootElement.GetProperty("recheck").GetProperty("waitedMinutes").GetInt32());
            var history = await HistoryAsync(create, source, clock, general.Id);
            Assert.Equal("fresh_evidence_checked", Assert.Single(history, item => item.Outcome == "rechecked").Reason);
            var queued = Assert.Single(history, item => item.Outcome == "queued");
            Assert.Equal("follow_up_missing", queued.Reason);
            await using (var before = create())
                Assert.Empty(await before.ChatMessages.ToArrayAsync());

            clock.Advance(TimeSpan.FromMinutes(15));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            await using var db = create();
            var message = Assert.Single(await db.ChatMessages.ToArrayAsync());
            Assert.Contains(PendingPayment, message.Content, StringComparison.Ordinal);
            Assert.Contains(pending.Url!, message.Content, StringComparison.Ordinal);
            Assert.Equal(message.Id, (await db.SentinelDecisions.SingleAsync(d => d.Id == queued.Id)).MessageId);
            Assert.Single(await db.Set<ProactiveNotification>().ToArrayAsync());
            Assert.Equal(2, model.Requests.Count);
        });

    [NodePostgresTests.PostgresFact]
    public Task ConfirmationThatArrivedJustBeforeTheWaitWasJudgedStillCancelsTheQueuedNotice() =>
        NodePostgresTests.WithDatabase(create => ConfirmationCancelsTheQueuedNoticeAsync(create, 27, pollsAfterTheRecheck: 1));

    [NodePostgresTests.PostgresFact]
    public Task ConfirmationThatArrivesWhileTheNoticeWaitsInTheDigestCancelsIt() =>
        NodePostgresTests.WithDatabase(create => ConfirmationCancelsTheQueuedNoticeAsync(create, 35, pollsAfterTheRecheck: 2));

    // Polls run every five minutes and a little late, so the wait is judged before the poll that reads the confirmation.
    private static async Task ConfirmationCancelsTheQueuedNoticeAsync(Func<AegisDbContext> create, int arrivalMinute,
        int pollsAfterTheRecheck)
    {
        var clock = new TestClock();
        var source = new ScriptedGmail();
        var model = new TestModel();
        var evaluator = new SentinelEvaluator(model);
        var general = await EnableAsync(create, source, clock);
        var started = clock.GetUtcNow();
        var pending = Payment("pending", "pagamento", clock, PendingPayment);
        var confirmed = Payment("confirmed", "confirmacao", clock, ConfirmedPayment) with { ObservedAt = started.AddMinutes(arrivalMinute) };
        var polls = 0;
        async Task PollAsync(params SentinelObservation[] observations)
        {
            source.OnRead(polls == 0 ? "initial" : $"poll-{polls}", $"poll-{++polls}", observations);
            var reads = source.ReadCursors.Count;
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Equal(reads + 1, source.ReadCursors.Count);
        }

        model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
        await PollAsync(pending);
        for (var poll = 0; poll < 5; poll++)
        {
            clock.Advance(TimeSpan.FromSeconds(310));
            await PollAsync();
        }

        // Minute 30: the wait is due and the next poll is not. Nothing was read since minute 25.
        clock.Set(started.AddMinutes(30));
        source.Current = pending;
        model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
        Assert.True(await RunAsync(create, source, evaluator, clock));
        Assert.Single(source.Rechecks);
        var queued = Assert.Single(await HistoryAsync(create, source, clock, general.Id), item => item.Outcome == "queued");
        Assert.Equal("follow_up_missing", queued.Reason);

        model.Enqueue(Notify(ConfirmedPayment, "ingresso-the-town", "pagamento-aprovado", check: KnownResult));
        for (var poll = 1; poll <= pollsAfterTheRecheck; poll++)
        {
            clock.Advance(TimeSpan.FromSeconds(310));
            if (poll == pollsAfterTheRecheck) await PollAsync(confirmed);
            else await PollAsync();
        }

        // The confirmation is judged knowing that the notice of another conversation still waits to be delivered.
        using (var input = JsonDocument.Parse(model.Requests[2].Request.InputItems![1].GetProperty("content").GetString()!))
        {
            var prior = Assert.Single(input.RootElement.GetProperty("history").EnumerateArray());
            Assert.Equal("pagamento", prior.GetProperty("threadKey").GetString());
            Assert.Equal("ingresso-the-town", prior.GetProperty("factKey").GetString());
            Assert.Equal("pending", prior.GetProperty("completion").GetString());
        }
        var history = await HistoryAsync(create, source, clock, general.Id);
        var cancelled = Assert.Single(history, item => item.Id == queued.Id);
        Assert.Equal("superseded", cancelled.Outcome);
        Assert.Equal("resolved_by_follow_up", cancelled.Reason);
        Assert.Equal("already_known", Assert.Single(history, item => item.Outcome == "silent").Reason);

        clock.Set(started.AddMinutes(46));
        await PollAsync();
        Assert.False(await RunAsync(create, source, evaluator, clock));
        Assert.Equal(3, model.Requests.Count);
        await using var final = create();
        Assert.All(await final.SentinelDecisions.ToArrayAsync(), decision => Assert.Null(decision.PendingSummary));
        Assert.Empty(await final.ChatMessages.ToArrayAsync());
        Assert.Empty(await final.Set<ProactiveNotification>().ToArrayAsync());
    }

    [NodePostgresTests.PostgresFact]
    public Task AFollowUpInTheSameThreadEndsTheWaitWithoutAskingTheModelAgain() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            var started = clock.GetUtcNow();
            var confirmed = Payment("confirmed", "pagamento", clock, ConfirmedPayment) with { ObservedAt = started.AddMinutes(2) };
            source.OnRead("initial", "after-pending", Payment("pending", "pagamento", clock, PendingPayment));
            model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            // The poll judges the confirmation on its own. The wait of its own conversation goes on until it is due.
            clock.Advance(TimeSpan.FromMinutes(5));
            source.OnRead("after-pending", "after-confirmation", confirmed);
            model.Enqueue(Notify(ConfirmedPayment, "ingresso-the-town", "pagamento-aprovado", check: KnownResult));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            var history = await HistoryAsync(create, source, clock, general.Id);
            Assert.Equal("already_known", Assert.Single(history, item => item.Outcome == "silent").Reason);
            Assert.Equal(started.AddMinutes(30), Assert.Single(history, item => item.Outcome == "deferred").RecheckAt);

            // With the self-check off, this answer would deliver the confirmation as if it were news.
            clock.Set(started.AddMinutes(30));
            source.OnRead("after-confirmation", "idle");
            source.Current = confirmed;
            model.Enqueue(Notify(ConfirmedPayment, "ingresso-the-town", "pagamento-aprovado", check: KnownResult));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            Assert.Single(source.Rechecks);
            Assert.Equal(2, model.Requests.Count);
            history = await HistoryAsync(create, source, clock, general.Id);
            Assert.Equal(2, history.Count);
            var ended = Assert.Single(history, item => item.Outcome == "rechecked");
            Assert.Equal("resolved_by_follow_up", ended.Reason);
            Assert.Null(ended.RecheckAt);
            clock.Advance(TimeSpan.FromMinutes(20));
            source.OnRead("idle", "idle-2");
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.False(await RunAsync(create, source, evaluator, clock));
            await using var db = create();
            Assert.Empty(await db.ChatMessages.ToArrayAsync());
        });

    [NodePostgresTests.PostgresFact]
    public Task AnUnrelatedEmailWithAnotherFactLeavesTheWaitAlone() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            var started = clock.GetUtcNow();
            source.OnRead("initial", "after-pending", Payment("pending", "pagamento", clock, PendingPayment));
            model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            clock.Advance(TimeSpan.FromMinutes(5));
            source.OnRead("after-pending", "after-newsletter",
                Payment("newsletter", "novidades", clock, "Confira as novidades da semana.") with { Subject = "Novidades" });
            model.Enqueue(JsonSerializer.Serialize(new
                { outcome = "silent", reason = "not_relevant", factKey = "novidades-da-semana", materialKey = "edicao-atual" }));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            // The waiting fact was shown to the model, which did not take the e-mail for its follow-up.
            using (var input = JsonDocument.Parse(model.Requests[1].Request.InputItems![1].GetProperty("content").GetString()!))
                Assert.Equal("ingresso-the-town",
                    Assert.Single(input.RootElement.GetProperty("history").EnumerateArray()).GetProperty("factKey").GetString());
            var waiting = Assert.Single(await HistoryAsync(create, source, clock, general.Id), item => item.Outcome == "deferred");
            Assert.Equal("awaiting_follow_up", waiting.Reason);
            Assert.Equal(started.AddMinutes(30), waiting.RecheckAt);
        });

    [NodePostgresTests.PostgresFact]
    public Task AWaitWhoseThreadNoLongerExistsEndsInSilence() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            var general = await EnableAsync(create, source, clock);
            source.OnRead("initial", "after-pending", Payment("pending", "pagamento", clock, PendingPayment));
            model.Enqueue(Notify(PendingPayment, "ingresso-the-town", "pagamento-pendente", check: KnownTransient));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            // The due poll comes first and finds nothing new. Then the wait is judged.
            clock.Advance(TimeSpan.FromMinutes(30));
            source.OnRead("after-pending", "idle");
            Assert.True(await RunAsync(create, source, evaluator, clock));
            Assert.Empty(source.Rechecks);
            Assert.True(await RunAsync(create, source, evaluator, clock));

            Assert.Single(source.Rechecks);
            var ended = Assert.Single(await HistoryAsync(create, source, clock, general.Id));
            Assert.Equal("rechecked", ended.Outcome);
            Assert.Equal("no_current_evidence", ended.Reason);
            Assert.Single(model.Requests);
            await using var db = create();
            Assert.Empty(await db.ChatMessages.ToArrayAsync());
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
        ISentinelEvaluator evaluator, TestClock clock, ISentinelDigestWriter? writer = null)
    {
        await using var db = create();
        return await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [source], evaluator, clock, digests: writer)
            .ProcessNextAsync(default);
    }

    private static string? SpeechText(ChatMessage message)
    {
        using var metadata = JsonDocument.Parse(message.MetadataJson!);
        return metadata.RootElement.GetProperty("speechText").GetString();
    }

    // Answers with the raw model text, so the real validation decides what the worker receives.
    private sealed class ScriptedWriter(Func<IReadOnlyList<string>, Task<string?>> answer) : ISentinelDigestWriter
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public async Task<IReadOnlyList<SentinelDigestLine>?> WriteAsync(IReadOnlyList<string> summaries, CancellationToken ct)
        {
            Calls.Add(summaries);
            return await answer(summaries) is { } text ? SentinelDigestWriter.Parse(text, summaries) : null;
        }
    }

    private static SentinelObservation Observation(string id, TestClock clock, string text) =>
        new(id, "entrega-seminario", clock.GetUtcNow(), "Entrega do seminário", "faculty@example.test", text, false, GmailUrl);

    private static string NotifyDeadline() => Notify(DeadlineChange, "prazo-seminario", "quarta-as-20h");

    private static SentinelObservation Payment(string id, string thread, TestClock clock, string text) =>
        new(id, thread, clock.GetUtcNow(), "Ingresso The Town", "ingressos@example.test", text, false,
            $"https://mail.google.com/mail/#all/{thread}");

    private static string Notify(string summary, string fact, string material, bool urgent = false, object? check = null) => JsonSerializer.Serialize(new
    {
        check, outcome = "notify", reason = "material_change", factKey = fact, materialKey = material,
        completion = "pending", summary, quote = summary, impactBasis = "direct_action",
        urgencyKind = urgent ? "immediate_risk" : null, urgencyQuote = urgent ? summary : null,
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

        public List<SentinelObservation> Rechecks { get; } = [];
        // What the thread holds when it is read again. Null: the thread is gone.
        public SentinelObservation? Current { get; set; }

        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct)
        {
            Rechecks.Add(prior);
            return Task.FromResult(Current);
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
