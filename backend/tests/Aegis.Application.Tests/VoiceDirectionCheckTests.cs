// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Voice;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class VoiceDirectionCheckTests
{
    private sealed class Gate(VoiceDirectionOutcome outcome) : IVoiceDirectionGate
    {
        public List<(string Role, string Content)>? Recent;
        public string? Utterance;
        public string? Before;
        public Task<VoiceDirectionOutcome> AttendAsync(IReadOnlyList<(string Role, string Content)> recent, string utterance, string before, CancellationToken cancellationToken)
        {
            Before = before;
            return AttendAsync(recent, utterance, cancellationToken);
        }
        public Task<VoiceDirectionOutcome> AttendAsync(IReadOnlyList<(string Role, string Content)> recent, string utterance, CancellationToken cancellationToken)
        {
            Recent = recent.ToList(); Utterance = utterance;
            return Task.FromResult(outcome);
        }
    }

    [Fact]
    public async Task TheAcceptedStartOfALongSpeechReachesTheJudgeAndAPlainCheckSendsNone()
    {
        var (db, id, now) = await Talk(2);
        var gate = new Gate(VoiceDirectionOutcome.NotDirected);
        var check = new VoiceDirectionCheck(gate, db, new Clock(now));
        Assert.Equal(VoiceDirectionOutcome.NotDirected, await check.JudgeAsync(id, " e então ela respondeu ", default, " quero saber o prazo "));
        Assert.Equal("e então ela respondeu", gate.Utterance); Assert.Equal("quero saber o prazo", gate.Before);
        await check.JudgeAsync(id, "outra fala", default);
        Assert.Equal("", gate.Before);
        Assert.Equal(VoiceDirectionOutcome.Unavailable, await check.JudgeAsync(id, "x", default, new string('a', VoiceDirectionCheck.MaximumTextCharacters + 1)));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    private static async Task<(AegisDbContext Db, Guid Id, DateTimeOffset Now)> Talk(int minutesAgo)
    {
        var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var conversation = new Conversation("teste");
        conversation.AddMessage(ChatRoles.User, "Qual é o prazo do contrato?", now.AddMinutes(-minutesAgo - 1));
        conversation.AddMessage(ChatRoles.Assistant, "O prazo é de doze meses.", now.AddMinutes(-minutesAgo));
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return (db, conversation.Id, now);
    }

    [Fact]
    public async Task ARecentTalkGivesTheJudgeItsContextAndAnOldOneOrNoTalkDoesNot()
    {
        var (db, id, now) = await Talk(2);
        var gate = new Gate(VoiceDirectionOutcome.Directed);
        var check = new VoiceDirectionCheck(gate, db, new Clock(now));
        Assert.Equal(VoiceDirectionOutcome.Directed, await check.JudgeAsync(id, " e se eu quiser renovar? ", default));
        Assert.Equal(2, gate.Recent!.Count);
        Assert.Equal("e se eu quiser renovar?", gate.Utterance);
        // Past five minutes the talk is over: the same words are judged as first words.
        var (oldDb, oldId, oldNow) = await Talk(9);
        var oldGate = new Gate(VoiceDirectionOutcome.NotDirected);
        Assert.Equal(VoiceDirectionOutcome.NotDirected, await new VoiceDirectionCheck(oldGate, oldDb, new Clock(oldNow)).JudgeAsync(oldId, "sim", default));
        Assert.Empty(oldGate.Recent!);
        var noTalk = new Gate(VoiceDirectionOutcome.Directed);
        await new VoiceDirectionCheck(noTalk, db, new Clock(now)).JudgeAsync(null, "sim", default);
        Assert.Empty(noTalk.Recent!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoTextIsNoVerdictAndTheJudgeIsNeverAsked(string text)
    {
        var (db, id, now) = await Talk(1);
        var gate = new Gate(VoiceDirectionOutcome.Directed);
        Assert.Equal(VoiceDirectionOutcome.Unavailable, await new VoiceDirectionCheck(gate, db, new Clock(now)).JudgeAsync(id, text, default));
        Assert.Null(gate.Utterance);
    }
}
