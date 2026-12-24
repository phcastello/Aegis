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
    [InlineData("Luís tinha contado que jogava com Marina")]
    [InlineData("Luís havia dito que ele e Marina viajaram")]
    [InlineData("Luís vai contar que os dois se mudaram")]
    [InlineData("Em março de 2025, Luís prefere chá")]
    [InlineData("Em março de 2025, Luís contou que ele e Marina viajaram")]
    [InlineData("Luís e Marina começaram a tocar violino")]
    [InlineData("Luís era amigo de Marina")]
    [InlineData("Luís não gosta de café")]
    [InlineData("Em junho de 2026 Luís planejava visitar Marina")]
    [InlineData("Entre agosto e setembro de 2024, Luís queria tocar com Marina")]
    [InlineData("Em maio de 2026, ao planejar a viagem, Luís contou que pretendia dormir na casa de Marina")]
    [InlineData("Luís disse detestar o violino de Marina")]
    [InlineData("Luís relatou ter pago o violino de Marina")]
    [InlineData("Luís contou que ele e seu parceiro venceram Marina")]
    [InlineData("Luís contou que jogava com a irmã dela e com seu primo")]
    [InlineData("Em janeiro de 2026 Luís se descreveu como alguém que admirava Marina")]
    public void OwnerDoingSomethingIsSubject(string text)
    {
        Assert.Equal(new OwnerDecision(OwnerLink.Linked, "sujeito"), Decide(text, others: 1));
    }

    [Theory]
    [InlineData("Luís tinha contado que Marina toca violino")]
    [InlineData("Luís havia dito que a Marina viaja")]
    [InlineData("Luís não contou que Marina viaja")]
    [InlineData("Luís tem relatado que o vizinho mudou")]
    [InlineData("Em março de 2025, Luís contou que Marina toca violino")]
    public void TellingAboutAnotherPersonInCompoundTensesIsNotParticipation(string text)
    {
        Assert.Equal(new OwnerDecision(OwnerLink.NotLinked, null), Decide(text));
    }

    [Theory]
    [InlineData("Marina é mãe de Fernanda, amiga de Luís", 2)]
    [InlineData("Em março de 2025, Marina conheceu Fernanda", 1)]
    [InlineData("Luís tinha contado que a amiga dele viajou", 1)]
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

    [Theory]
    [InlineData("Marina convidou Luís para o ensaio")]
    [InlineData("Em março de 2025, a professora Marina convidou Luís para um projeto")]
    [InlineData("Em junho, a gata caiu. Luís relatou que ela já aceitava carinho")]
    [InlineData("Luís descreveu o violino de Marina")]
    [InlineData("Luís contou que depois de um mês Marina voltou")]
    public void UnclearSubjectStaysUndetermined(string text) =>
        Assert.Equal(OwnerLink.Undetermined, Decide(text, others: 1).Link);
}
