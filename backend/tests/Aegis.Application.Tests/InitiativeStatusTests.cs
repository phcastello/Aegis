// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

// What the screen and the chat tool are told, read from a stored cursor.
public sealed class InitiativeStatusTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 20, 15, 0, 0, TimeSpan.Zero);

    // A pass that began long ago and never finished: late while the initiative runs, and nothing to say once the owner paused it.
    private const string OldPass = """
        {"ledger":[],"position":"00100","covered":100,"pool":1000,"passStart":"2027-02-01","nextQuietAt":"2027-03-01T13:00:00+00:00"}
        """;

    [Fact]
    public void AnActiveInitiativeWithAnOldPassIsLate()
    {
        var status = InitiativeSource.ReadStatus(OldPass, Now.AddHours(1), Now);
        Assert.True(status.Late);
        Assert.NotNull(status.NextRunAt);
    }

    [Fact]
    public void APausedOrOffInitiativeHasNoNextLookAndIsNeverLate()
    {
        var status = InitiativeSource.ReadStatus(OldPass, Now.AddHours(1), Now, active: false);
        Assert.False(status.Late);
        Assert.Null(status.NextRunAt);
        Assert.Equal(1000, status.Pool);
    }

    [Fact]
    public void ANoticeStillHeldIsWaitingAndOnlyOneDeliveredIsTold()
    {
        const string cursor = """
            {"ledger":[{"subject":"Prazo A","question":"Qual o prazo A?","outcome":"notified","reason":"deadline","date":"2027-03-20","next":"2027-04-20"},
            {"subject":"Prazo B","question":"Qual o prazo B?","outcome":"notified","reason":"deadline","date":"2027-03-19","next":"2027-04-19"}],
            "covered":5,"pool":10,"passStart":"2027-03-19",
            "held":[{"id":"x","threadKey":"k","observedAt":"2027-03-20T14:00:00+00:00","subject":"Prazo A","sender":"","text":"Aviso A","isRead":null,"url":"https://f.example.test/a"}]}
            """;
        var status = InitiativeSource.ReadStatus(cursor, Now, Now);
        var waiting = Assert.Single(status.Subjects!, subject => subject.Subject == "Prazo A");
        Assert.True(waiting.Waiting);
        Assert.False(waiting.Told);
        Assert.Contains("conversa terminar", waiting.Why);
        var told = Assert.Single(status.Subjects!, subject => subject.Subject == "Prazo B");
        Assert.True(told.Told);
        Assert.False(told.Waiting);
        Assert.Contains(status.Recent, line => line.Contains("Prazo A") && line.Contains("aviso guardado"));
    }

    [Fact]
    public void AMemoryBiggerThanTheRotationCanReadInTheBoundIsSaidToBeTooBig()
    {
        var size = InitiativeSource.ReadableCharacters;
        var big = InitiativeSource.ReadStatus($$"""{"ledger":[],"covered":10,"pool":3000,"poolChars":{{size + 1}},"passStart":"2027-03-19"}""", Now, Now);
        Assert.True(big.TooBig);
        Assert.Equal(size, big.ReadableChars);
        var fits = InitiativeSource.ReadStatus($$"""{"ledger":[],"covered":10,"pool":3000,"poolChars":{{size}},"passStart":"2027-03-19"}""", Now, Now);
        Assert.False(fits.TooBig);
    }

    // An entry refused for personal data, from a cursor that never checked the title, shows a neutral title.
    [Fact]
    public void ARefusedSubjectFromAnOlderCursorShowsNoTitle()
    {
        const string cursor = """
            {"ledger":[{"subject":"Caso de Fulana","question":null,"outcome":"refused","reason":"contains_person_name","date":"2027-03-19","next":"2027-03-26"}],
            "covered":5,"pool":10,"passStart":"2027-03-19"}
            """;
        var status = InitiativeSource.ReadStatus(cursor, Now, Now);
        Assert.DoesNotContain("Fulana", Assert.Single(status.Subjects!).Subject);
        Assert.DoesNotContain("Fulana", string.Join(' ', status.Recent));
    }
}
