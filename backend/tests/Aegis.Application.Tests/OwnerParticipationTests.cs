// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.MemoryAdmin;
using Xunit;

namespace Aegis.Application.Tests;

// Fictional names only. Owner is "Luís" in every case; other participants are counted, not named.
public sealed class OwnerParticipationTests
{
    private const string Owner = "Luís";

    private static OwnerDecision Decide(string text, int others = 1, string? relationRole = null, bool firstPerson = false) =>
        OwnerParticipation.Decide(Owner, text, relationRole, others, firstPerson);

    [Fact]
    public void RelationWithOwnerAtOneEndSettlesTheRole()
    {
        Assert.Equal(new OwnerDecision(OwnerLink.Linked, "sujeito"), Decide("Marina conhece o vizinho", 1, "sujeito"));
        Assert.Equal(new OwnerDecision(OwnerLink.Linked, "envolvido"), Decide("Marina conhece o vizinho", 1, "envolvido"));
    }

    [Fact]
    public void PurelyPersonalMemoryWithoutOtherParticipantsIsSubject()
    {
        Assert.Equal(OwnerLink.Linked, Decide("Luís gosta de pão", others: 0).Link);
        Assert.Equal(OwnerLink.Linked, Decide("Gosto de pão", others: 0, firstPerson: true).Link);
    }

    [Fact]
    public void TellingAboutAnotherPersonIsNotParticipation()
    {
        Assert.Equal(new OwnerDecision(OwnerLink.NotLinked, null), Decide("Luís contou que Marina toca violino"));
    }

    [Theory]
    [InlineData("Luís contou que ele e Marina começaram a tocar violino juntos")]
    [InlineData("Luís contou que os dois começaram a tocar violino")]
    [InlineData("Luís contou que jogava com Marina")]
    [InlineData("Luís prefere chá")]
    public void OwnerDoingSomethingIsSubject(string text)
    {
        Assert.Equal(new OwnerDecision(OwnerLink.Linked, "sujeito"), Decide(text, others: 1));
    }

    [Theory]
    [InlineData("Marina é mãe de Fernanda, amiga de Luís", 2)]
    [InlineData("Luís contou que o irmão dele toca violino", 1)]
    [InlineData("Luís contou que a amiga dele viajou", 1)]
    [InlineData("Luís contou a história do pai", 1)]
    [InlineData("Ontem Luís jogou futebol", 1)]
    [InlineData("Luís contou que", 1)]
    public void AnythingElseIsUndetermined(string text, int others)
    {
        Assert.Equal(OwnerLink.Undetermined, Decide(text, others).Link);
    }

    [Fact]
    public void AccentsDoNotChangeTheOwnerMatch()
    {
        Assert.Equal(OwnerLink.Linked, Decide("Luis prefere chá").Link);
    }
}
