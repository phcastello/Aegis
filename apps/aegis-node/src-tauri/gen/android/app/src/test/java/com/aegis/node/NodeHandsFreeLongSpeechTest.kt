package com.aegis.node

import com.aegis.node.HandsFreeLongSpeech.Step
import com.aegis.node.HandsFreeLongSpeech.Verdict
import org.junit.Assert.*
import org.junit.Test

/** A fake clock is just the sample count: 16000 samples are one second. */
class NodeHandsFreeLongSpeechTest {
    private fun s(seconds:Double)=(seconds*16000).toInt()
    private class Fixture(supported:Boolean=true,accept:Boolean=true) {
        val asks=mutableListOf<Boolean>()
        val speech=HandsFreeLongSpeech({asks.add(true);accept})
        val supported=supported
        var position=0
        /** Speaks until the given second; a dip of 300 ms is heard every 2 s. Returns the last step. */
        fun speakTo(seconds:Double,endAtLimit:Boolean=true):Step {
            var last=Step.GO_ON
            while(position<(seconds*16000).toInt()) {
                position+=3200
                val quiet=if(position%32000<4800)4800 else 0
                last=speech.step(position,quiet,supported)
                if(last!=Step.GO_ON && endAtLimit)return last
            }
            return last
        }
        /** Speech that brings a new word to every check: answers each check as it is asked, up to the given second. */
        fun speakAnsweringEveryCheck(seconds:Double,words:(Int)->Int={it*10}):Step {
            var last=Step.GO_ON
            while(position<(seconds*16000).toInt()) {
                val before=asks.size
                last=speakTo(minOf(seconds,(position+3200)/16000.0+0.001),endAtLimit=true)
                if(asks.size>before)speech.verdict(Verdict.FOR_HER,words(asks.size))
                if(last!=Step.GO_ON)return last
            }
            return last
        }
    }

    @Test fun theSecondCheckWaitsWhileTheFirstOneIsStillUnanswered() {
        val f=Fixture()
        f.speakTo(27.0,endAtLimit=false)
        assertEquals(listOf(true),f.asks)
        f.speech.verdict(Verdict.UNKNOWN,3)
        f.speakTo(29.0,endAtLimit=false)
        assertEquals(listOf(true,true),f.asks)
    }

    @Test fun aPositiveCheckExtendsOneMoreIntervalAndAnotherCheckComesThen() {
        val f=Fixture()
        assertEquals(Step.GO_ON,f.speakTo(16.0))
        assertEquals(listOf(true),f.asks)
        f.speech.verdict(Verdict.FOR_HER,5)
        assertTrue(f.speech.limit<HandsFreeLongSpeech.ABSOLUTE_SAMPLES)
        assertEquals(Step.GO_ON,f.speakTo(30.0))
        assertEquals(listOf(true),f.asks)
        f.speakTo(36.5)
        assertEquals(listOf(true,true),f.asks)
        f.speech.verdict(Verdict.FOR_HER,12)
        assertEquals(Step.GO_ON,f.speakTo(45.0))
    }

    @Test fun aShortReplyAndNoiseEndsAtTheSecondCheckBecauseItsTextHasNoNewWords() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.FOR_HER,1)
        f.speakTo(36.5)
        assertEquals(2,f.asks.size)
        // The words are those said after the accepted ones: none.
        f.speech.verdict(Verdict.FOR_HER,0)
        assertEquals(Step.END,f.speech.step(f.position+3200,0,true))
        assertTrue(f.position<s(40.0))
    }

    @Test fun realSpeechWithNewWordsAtEveryCheckIsKeptUpToTwoMinutesWithAtMostSixChecks() {
        val f=Fixture()
        assertEquals(Step.END,f.speakAnsweringEveryCheck(130.0))
        assertTrue("ended at ${f.position}",f.position>=s(119.0) && f.position<=s(120.0)+3200)
        assertEquals(6,f.asks.size)
        assertTrue(f.speech.forHer)
    }

    @Test fun speechNotForHerIsDiscardedAtTheCheck() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.NOT_FOR_HER,3)
        assertEquals(Step.DISCARD,f.speech.step(f.position+3200,0,true))
    }

    @Test fun judgeDownGoesOnToThirtySecondsAsksOnceMoreAndThenEndsWhereItIs() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.UNKNOWN,3)
        assertEquals(Step.GO_ON,f.speakTo(25.0))
        f.speakTo(28.0);assertEquals(listOf(true,true),f.asks)
        f.speech.verdict(Verdict.UNKNOWN,6)
        assertEquals(Step.END,f.speech.step(f.position+3200,0,true))
        // No verdict at all ends at 30 s.
        val g=Fixture();g.speakTo(29.0)
        assertEquals(Step.END,g.speakTo(31.0))
        assertTrue(g.position<=s(30.0)+3200)
    }

    @Test fun anAskThatCannotBeSentCountsAsNoVerdict() {
        val f=Fixture(accept=false)
        f.speakTo(16.0);assertEquals(HandsFreeLongSpeech.UNKNOWN_LIMIT_SAMPLES,f.speech.limit)
        f.speakTo(28.0);assertEquals(2,f.asks.size)
    }

    @Test fun theLastFifteenSecondsBeforeTwoMinutesWarn() {
        val f=Fixture();f.speakAnsweringEveryCheck(104.0);assertFalse(f.speech.warning(f.position))
        f.speakAnsweringEveryCheck(106.0);assertTrue(f.speech.warning(f.position))
    }

    @Test fun aPauseBeforeFifteenSecondsNeverAsksAndOneAfterAsksOnceWhateverTheAnswer() {
        val early=Fixture();early.speakTo(14.0);assertTrue(early.asks.isEmpty())
        val late=Fixture();late.speakTo(16.4);late.speech.verdict(Verdict.FOR_HER,4)
        assertEquals(1,late.asks.size)
    }

    @Test fun aSlowAnswerAfterTwentySecondsStillCountsBecauseTheCaptureWentOn() {
        val f=Fixture();f.speakTo(16.0)
        assertEquals(Step.GO_ON,f.speakTo(24.0))
        f.speech.verdict(Verdict.FOR_HER,4)
        assertEquals(Step.GO_ON,f.speakTo(30.0))
    }

    @Test fun anOldServerKeepsTwentySecondsAndNeverAsks() {
        val f=Fixture(supported=false)
        assertEquals(Step.END,f.speakTo(25.0));assertTrue(f.asks.isEmpty());assertTrue(f.position<=s(20.0)+3200)
    }

    @Test fun theCaptureGrowsItsBufferAndLimitOnlyWhenTold() {
        val classifier=HandsFreeSpeechClassifier{true}
        val capture=HandsFreeCommandCapture(ShortArray(320000),0,classifier)
        val block=ShortArray(3200){(it%200*100-10000).toShort()}
        var ended=false;var blocks=0
        while(!ended&&blocks<200){ended=capture.append(block,block.size);blocks++}
        assertEquals(100,blocks);assertEquals(320000,capture.length)
        val longer=HandsFreeCommandCapture(ShortArray(320000),0,classifier)
        longer.extendLimit(HandsFreeLongSpeech.ABSOLUTE_SAMPLES)
        ended=false;blocks=0
        while(!ended&&blocks<700){ended=longer.append(block,block.size);blocks++}
        assertEquals(600,blocks);assertEquals(HandsFreeLongSpeech.ABSOLUTE_SAMPLES,longer.length)
        assertEquals(HandsFreeLongSpeech.ABSOLUTE_SAMPLES,longer.pcm.size)
        assertEquals(44+HandsFreeLongSpeech.ABSOLUTE_SAMPLES*2,handsFreeWav(longer.pcm,longer.length).size)
    }

    @Test fun aCheckThatFoundNoWordsEndsTheCaptureWhereItIs() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.NO_WORDS,0)
        assertEquals(Step.END,f.speech.step(f.position+3200,0,true))
    }

    @Test fun anEndedCaptureNeverAsksAgainEvenIfAnotherCheckWasDue() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.FOR_HER,2)
        f.speakTo(35.0,endAtLimit=false);f.speech.verdict(Verdict.FOR_HER,0)
        val asked=f.asks.size
        assertEquals(Step.END,f.speech.step(s(60.0),4800,true))
        assertEquals(asked,f.asks.size)
    }

    @Test fun aNotForHerVerdictAfterAPositiveOneDoesNotThrowAwayWhatWasAccepted() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.FOR_HER,2)
        f.speakTo(36.5);f.speech.verdict(Verdict.NOT_FOR_HER,6)
        assertEquals(Step.GO_ON,f.speech.step(f.position+3200,0,true))
        assertFalse(f.speech.discarded)
    }

    @Test fun wordsAreCountedByWhitespaceAndBlankTextHasNone() {
        assertEquals(0,HandsFreeLongSpeech.wordsOf("  \n "))
        assertEquals(3,HandsFreeLongSpeech.wordsOf(" um  dois\ntrês "))
    }
}
