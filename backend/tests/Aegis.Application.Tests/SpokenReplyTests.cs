// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Voice;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class SpokenReplyTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(100)]
    public void SpeaksEachSentenceWhateverTheChunkSize(int size)
    {
        Assert.Equal(new[] { "Paris.", "Essa foi fácil." }, Feed("<fala>Paris. Essa foi fácil.</fala>", size));
    }

    [Fact]
    public void FirstSentenceIsReturnedWhenTheNextLetterArrives()
    {
        var reader = new SpokenReplyReader();
        Assert.Empty(reader.Append("<fala>Paris. "));
        Assert.Equal(new[] { "Paris." }, reader.Append("E"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(1000)]
    public void TextBeforeTheTagIsNeverSpoken(int size)
    {
        Assert.Equal(new[] { "Oi." }, Feed("Vou pensar... Amanhã é 17/12, então. <fala>Oi.</fala>", size));
    }

    [Fact]
    public void OpenTagSplitAcrossDeltasIsRecognised()
    {
        var reader = new SpokenReplyReader();
        Assert.Empty(reader.Append("<fa"));
        Assert.False(reader.Opened);
        Assert.Empty(reader.Append("la>Oi"));
        Assert.True(reader.Opened);
        Assert.Equal(new[] { "Oi." }, reader.Append(". </fala>"));
    }

    [Fact]
    public void CloseTagSplitAcrossDeltasNeverLeaksIntoAUnit()
    {
        var units = new List<string>();
        var reader = new SpokenReplyReader();
        foreach (var delta in new[] { "<fala>Oi. Tudo", " bem</fa", "la>" })
            units.AddRange(reader.Append(delta));
        units.AddRange(reader.Complete());
        Assert.Equal(new[] { "Oi.", "Tudo bem" }, units);
        Assert.All(units, unit => Assert.DoesNotContain("<", unit));
    }

    [Theory]
    [InlineData("Dr. Silva chegou.", "Dr. Silva chegou.")]
    [InlineData("J. K. Rowling escreveu.", "J. K. Rowling escreveu.")]
    [InlineData("Custa 3.5 reais.", "Custa 3.5 reais.")]
    [InlineData("Fica a aprox. dez metros.", "Fica a aprox. dez metros.")]
    public void AbbreviationsAndDecimalsDoNotEndASentence(string text, string expected)
    {
        Assert.Equal(new[] { expected }, Feed("<fala>" + text + "</fala>", 1));
    }

    [Fact]
    public void QuestionExclamationAndEllipsisEachEndASentence()
    {
        Assert.Equal(new[] { "Sério?", "Sim!", "Certo…", "Vamos." }, Feed("<fala>Sério? Sim! Certo… Vamos.</fala>", 1));
    }

    [Fact]
    public void ClosingQuoteStaysWithItsSentence()
    {
        Assert.Equal(new[] { "Ele disse \"Não.\"", "Depois saiu." }, Feed("<fala>Ele disse \"Não.\" Depois saiu.</fala>", 1));
    }

    [Fact]
    public void NewlinesCollapseToOneSpace()
    {
        Assert.Equal(new[] { "Primeira linha.", "Segunda." }, Feed("<fala>Primeira\nlinha.\n\nSegunda.</fala>", 5));
    }

    [Fact]
    public void CompleteReturnsTheUnterminatedTail()
    {
        var reader = new SpokenReplyReader();
        Assert.Equal(new[] { "Pronto." }, reader.Append("<fala>Pronto. Falta"));
        Assert.Equal(new[] { "Falta" }, reader.Complete());
        Assert.Empty(reader.Complete());
    }

    [Fact]
    public void CompleteReturnsNothingWhenTheTagWasNeverOpened()
    {
        var reader = new SpokenReplyReader();
        Assert.Empty(reader.Append("Sem tag."));
        Assert.Empty(reader.Complete());
        Assert.False(reader.Opened);
    }

    [Fact]
    public void TextAfterTheCloseTagIsNotSpoken()
    {
        Assert.Equal(new[] { "Um." }, Feed("<fala>Um.</fala> lixo depois", 1));
    }

    [Fact]
    public void OverLongUnitIsSplitIntoSpeakableSegments()
    {
        var longText = string.Join(" ", Enumerable.Repeat("palavra", 300));
        var units = Feed("<fala>" + longText + "</fala>", 200);
        Assert.True(units.Count > 1);
        Assert.All(units, unit => Assert.True(unit.Length <= FinalSpeechSegments.MaxSegmentCharacters));
        Assert.Equal(longText, string.Join(" ", units));
    }

    [Fact]
    public void StripKeepsOnlyTheTaggedText()
    {
        Assert.Equal("Oi.", SpokenReply.Strip("Vou pensar. <fala>Oi.</fala> Obrigado."));
    }

    [Fact]
    public void StripWithoutTagReturnsTheTextCollapsed()
    {
        Assert.Equal("Olá tudo bem", SpokenReply.Strip("  Olá   tudo\nbem "));
    }

    [Fact]
    public void StripJoinsTwoTaggedParts()
    {
        Assert.Equal("Um. Dois.", SpokenReply.Strip("<fala>Um.</fala> lixo <fala>Dois.</fala>"));
    }

    [Fact]
    public void StripMissingCloseTagTakesTheRest()
    {
        Assert.Equal("Até o fim", SpokenReply.Strip("<fala>Até o fim"));
    }

    [Theory]
    [InlineData("<fala>A?</fala><continua/>")]
    [InlineData("<fala>A?</fala>\n<continua>")]
    [InlineData("<fala>A?<continua/></fala>")]
    public void ContinuesWhenTheMarkFollowsOrSitsInsideTheLastSpokenBlock(string text)
    {
        Assert.True(SpokenReply.Continues(text));
    }

    [Theory]
    [InlineData("<fala>A?</fala>")]
    [InlineData("<continua/><fala>A.</fala>")]
    [InlineData("<fala>A?<continua/></fala> Depois: <fala>B.</fala>")]
    [InlineData("")]
    public void DoesNotContinueWithoutAMarkInOrAfterTheLastSpokenBlock(string text)
    {
        Assert.False(SpokenReply.Continues(text));
    }

    [Fact]
    public void StripRemovesTheContinueMark()
    {
        Assert.Equal("Oi.", SpokenReply.Strip("<fala>Oi.</fala><continua/>"));
        Assert.Equal("Vou ver.", SpokenReply.Strip("Vou ver.<continua/>"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(1000)]
    public void AMarkMisplacedInsideTheBlockIsNeverSpoken(int size)
    {
        Assert.Equal(new[] { "Quer mais?" }, Feed("<fala>Quer mais?<continua/></fala>", size));
        Assert.Equal(new[] { "Primeira.", "Quer mais?" }, Feed("<fala>Primeira. <continua/>Quer mais?</fala>", size));
    }

    private static List<string> Feed(string text, int size)
    {
        var reader = new SpokenReplyReader();
        var units = new List<string>();
        for (var start = 0; start < text.Length; start += size)
            units.AddRange(reader.Append(text.Substring(start, Math.Min(size, text.Length - start))));
        units.AddRange(reader.Complete());
        return units;
    }
}
