// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Calendar.Tools;
using Aegis.Application.Tools;
using Aegis.Domain;
using Xunit;

namespace Aegis.Application.Tests;

public sealed partial class CalendarTests
{
    [Fact]
    public async Task ImmediateUpdateBatchResolvesEachCalendarAndAuditsOriginalUserRequest()
    {
        using var f = new Fixture();
        f.Google.AddCalendar("estudos", "Estudos");
        f.Google.AddEvent("same");
        f.Google.AddEvent("same", "estudos");
        await new CalendarListEventsTool(f.Calendar, f.ToolContext).ExecuteAsync(Empty, await f.Context());
        var request = await f.Context("Renomeie os dois eventos, para Grafos na agenda principal e Sistemas Distribuídos em Estudos.");
        var result = await f.Update.ExecuteAsync(Args(new
        {
            events = new[]
            {
                new { eventId = "same", calendarId = "primary", summary = "Grafos" },
                new { eventId = "same", calendarId = "estudos", summary = "Sistemas Distribuídos" }
            }
        }), request);

        Assert.True(result.Success, result.Content);
        var batch = JsonDocument.Parse(result.Content).RootElement;
        Assert.Equal("completed", batch.GetProperty("status").GetString());
        Assert.True(batch.GetProperty("verified").GetBoolean());
        var results = batch.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(2, results.Length);
        Assert.All(results, item => Assert.True(item.GetProperty("result").GetProperty("verified").GetBoolean()));
        Assert.Equal("Grafos", f.Google.Events["same"]["summary"]!.GetValue<string>());
        Assert.Equal("Sistemas Distribuídos", f.Google.EventsFor("estudos")["same"]["summary"]!.GetValue<string>());
        Assert.Equal(2, f.Google.Mutations);
        Assert.Equal(2, f.Db.PendingCalendarActions.Count());
        Assert.All(f.Db.PendingCalendarActions, action =>
        {
            Assert.Equal(CalendarActionTypes.Update, action.ActionType);
            Assert.NotNull(action.ExecutedAt);
            Assert.Null(action.ConfirmedAt);
        });
        Assert.Equal(2, f.Db.CalendarActionAudits.Count());
        Assert.All(f.Db.CalendarActionAudits, audit =>
        {
            Assert.True(audit.Success);
            Assert.Equal(request.UserMessageId, audit.UserConfirmationMessageId);
        });
        Assert.Null(await f.Db.GetLatestOpenPendingCalendarActionAsync(f.ConversationId));
    }

    [Fact]
    public async Task ImmediateDeleteBatchReplayVerifiesCompletedDeletesWithoutSendingThemAgain()
    {
        using var f = new Fixture();
        f.Google.AddEvent("aula-1");
        f.Google.AddEvent("aula-2");
        f.Google.AddEvent("aula-mantida");
        await f.Observe();
        var args = Args(new { events = new[] { new { eventId = "aula-1" }, new { eventId = "aula-2" } } });
        var request = await f.Context("Exclua as duas aulas de revisão.");

        var first = await f.Delete.ExecuteAsync(args, request);
        Assert.True(first.Success, first.Content);
        f.Db.ChangeTracker.Clear();
        var replay = new CalendarDeleteEventTool(f.Db, f.Calendar, new(f.Db));
        var second = await replay.ExecuteAsync(args, request);
        Assert.True(second.Success, second.Content);
        Assert.True(JsonDocument.Parse(second.Content).RootElement.GetProperty("verified").GetBoolean());
        Assert.Equal("aula-mantida", Assert.Single(f.Google.Events).Key);
        Assert.Equal(2, f.Google.Mutations);
        Assert.Equal(2, f.Db.PendingCalendarActions.Count());
        Assert.All(f.Db.PendingCalendarActions, action =>
        {
            Assert.Equal(CalendarActionTypes.Delete, action.ActionType);
            Assert.NotNull(action.ExecutedAt);
            Assert.Null(action.ConfirmedAt);
        });
    }

    [Theory]
    [InlineData("""{"events":[{"eventId":"event1","summary":"Novo"},{"eventId":"event1","calendarId":"primary","summary":"Outra alteração"}]}""")]
    [InlineData("""{"events":[{"eventId":"event1","summary":"Novo"},{"eventId":"unknown","summary":"Outro"}]}""")]
    [InlineData("""{"events":[{"eventId":"event1","summary":"Novo"},{"eventId":"event2","description":null}]}""")]
    [InlineData("""{"events":[{"eventId":"event1","summary":"Novo"},{"eventId":"event2","events":[]}]}""")]
    [InlineData("""{"events":[{"eventId":"event1","summary":"Novo"}],"eventId":"event2","summary":"Outro"}""")]
    [InlineData("""{"events":[]}""")]
    public async Task InvalidOrUnobservedBatchSelectionPreventsAllWrites(string json)
    {
        using var f = new Fixture();
        f.Google.AddEvent();
        f.Google.AddEvent("event2");
        await f.Observe();
        var result = await f.Update.ExecuteAsync(JsonDocument.Parse(json).RootElement, await f.Context("Altere os dois eventos."));

        Assert.False(result.Success);
        Assert.Equal(0, f.Google.Mutations);
        Assert.Empty(f.Db.PendingCalendarActions);
        Assert.All(f.Google.Events.Values, item => Assert.Equal("Evento", item["summary"]!.GetValue<string>()));
    }

    [Fact]
    public async Task DeleteBatchRequiresAllTargetsToBeObservedInThisConversation()
    {
        using var f = new Fixture();
        f.Google.AddEvent("observed");
        await f.Observe();
        f.Google.AddEvent("from-another-selection");
        var args = Args(new { events = new[] { new { eventId = "observed" }, new { eventId = "from-another-selection" } } });
        var result = await f.Delete.ExecuteAsync(args, await f.Context("Exclua os eventos selecionados."));

        Assert.False(result.Success);
        Assert.Equal(0, f.Google.Mutations);
        Assert.Equal(2, f.Google.Events.Count);
        Assert.Empty(f.Db.PendingCalendarActions);
    }

    [Fact]
    public async Task ImmediateBatchReportsVerifiedDeniedAndUncertainMutationsSeparately()
    {
        using var f = new Fixture();
        f.Google.AddEvent("event1");
        f.Google.AddCalendar("readonly", "Somente leitura", "reader");
        f.Google.AddEvent("event2", "readonly");
        f.Google.AddEvent("event3");
        await new CalendarListEventsTool(f.Calendar, f.ToolContext).ExecuteAsync(Empty, await f.Context());
        f.Google.MutationCountBeforeFailedGets = 1;
        f.Google.FailGetsAfterMutation = true;
        var result = await f.Update.ExecuteAsync(Args(new
        {
            events = new[]
            {
                new { eventId = "event1", summary = "Primeiro" },
                new { eventId = "event2", summary = "Segundo" },
                new { eventId = "event3", summary = "Terceiro" }
            }
        }), await f.Context("Renomeie esses três eventos."));

        Assert.False(result.Success);
        var body = JsonDocument.Parse(result.Content).RootElement;
        Assert.Equal("partial", body.GetProperty("status").GetString());
        Assert.False(body.GetProperty("verified").GetBoolean());
        Assert.Equal(1, body.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, body.GetProperty("failed").GetInt32());
        Assert.Equal(1, body.GetProperty("unknown").GetInt32());
        var results = body.GetProperty("results").EnumerateArray().ToArray();
        Assert.True(results[0].GetProperty("success").GetBoolean());
        Assert.Equal("calendar_write_access_denied", results[1].GetProperty("errorCode").GetString());
        Assert.Equal("unknown", results[2].GetProperty("result").GetProperty("status").GetString());
        Assert.Equal(2, f.Google.Mutations);
        Assert.Equal("Evento", f.Google.EventsFor("readonly")["event2"]["summary"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(CalendarActionTypes.Update)]
    [InlineData(CalendarActionTypes.Delete)]
    public async Task ImmediateUncertainMutationIsVerifiedAfterReloadBeforeRetransmitting(string actionType)
    {
        using var f = new Fixture();
        f.Google.AddEvent();
        await f.Observe();
        var deleting = actionType == CalendarActionTypes.Delete;
        var args = deleting ? Args(new { eventId = "event1" }) : Args(new { eventId = "event1", summary = "Mudou" });
        IAegisTool tool = deleting ? f.Delete : f.Update;
        var request = await f.Context(deleting ? "Exclua o evento." : "Renomeie o evento para Mudou.");
        f.Google.FailGetsAfterMutation = true;

        var first = await tool.ExecuteAsync(args, request);
        Assert.Equal("calendar_action_outcome_unknown", first.ErrorCode);
        Assert.True(Assert.Single(f.Db.PendingCalendarActions).MayHaveAppliedChanges);
        Assert.Equal("calendar_action_outcome_unknown", (await tool.ExecuteAsync(args, request)).ErrorCode);
        Assert.Equal(1, f.Google.Mutations);

        f.Db.ChangeTracker.Clear();
        f.Google.FailGetsAfterMutation = false;
        IAegisTool resumed = deleting
            ? new CalendarDeleteEventTool(f.Db, f.Calendar, new(f.Db))
            : new CalendarUpdateEventTool(f.Db, f.Calendar, new(f.Db));
        var result = await resumed.ExecuteAsync(args, await f.Context("Tente concluir de novo o pedido anterior."));
        Assert.True(result.Success, result.Content);
        Assert.True(JsonDocument.Parse(result.Content).RootElement.GetProperty("verified").GetBoolean());
        Assert.Equal(1, f.Google.Mutations);
        var action = Assert.Single(f.Db.PendingCalendarActions);
        Assert.NotNull(action.ExecutedAt);
        Assert.Null(action.ConfirmedAt);
    }

    [Fact]
    public async Task AStillUncertainExplicitRetryCannotRetransmitTwiceInItsOwnTurn()
    {
        using var f = new Fixture();
        f.Google.AddEvent();
        await f.Observe();
        f.Google.IgnorePut = true;
        var args = Args(new { eventId = "event1", summary = "Mudou" });
        var original = await f.Context("Renomeie o evento para Mudou.");
        Assert.Equal("calendar_action_outcome_unknown", (await f.Update.ExecuteAsync(args, original)).ErrorCode);
        Assert.Equal(1, f.Google.Mutations);

        var retry = await f.Context("Tente novamente a mesma alteração.");
        Assert.Equal("calendar_action_outcome_unknown", (await f.Update.ExecuteAsync(args, retry)).ErrorCode);
        Assert.Equal(2, f.Google.Mutations);
        f.Db.ChangeTracker.Clear();
        var resumed = new CalendarUpdateEventTool(f.Db, f.Calendar, new(f.Db));
        Assert.Equal("calendar_action_outcome_unknown", (await resumed.ExecuteAsync(args, retry)).ErrorCode);
        Assert.Equal(2, f.Google.Mutations);
        Assert.Single(f.Db.PendingCalendarActions);
        Assert.Equal("Evento", f.Google.Events["event1"]["summary"]!.GetValue<string>());
    }
}
