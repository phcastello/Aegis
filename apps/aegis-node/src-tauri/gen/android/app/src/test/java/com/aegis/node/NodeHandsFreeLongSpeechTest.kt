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
        val speech=HandsFreeLongSpeech({judge->asks.add(judge);accept})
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
    }

    @Test fun theSecondCheckWaitsWhileTheFirstOneIsStillUnanswered() {
        val f=Fixture()
        f.speakTo(27.0,endAtLimit=false)
        assertEquals(listOf(true),f.asks)
        f.speech.verdict(Verdict.UNKNOWN)
        f.speakTo(29.0,endAtLimit=false)
        assertEquals(listOf(true,true),f.asks)
    }

    @Test fun fortyFiveSecondsForHerIsOneCommandWithoutACutAtTwentySeconds() {
        val f=Fixture()
        assertEquals(Step.GO_ON,f.speakTo(16.0))
        assertEquals(listOf(true),f.asks)
        f.speech.verdict(Verdict.FOR_HER)
        assertEquals(Step.GO_ON,f.speakTo(45.0))
        assertEquals(HandsFreeLongSpeech.ABSOLUTE_SAMPLES,f.speech.limit)
        // The check is asked once; later only plain commits keep the provider's segments short.
        assertEquals(1,f.asks.count{it});assertTrue(f.asks.drop(1).none{it})
    }

    @Test fun speechNotForHerIsDiscardedAtTheCheck() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.NOT_FOR_HER)
        assertEquals(Step.DISCARD,f.speech.step(f.position+3200,0,true))
    }

    @Test fun judgeDownGoesOnToThirtySecondsAsksOnceMoreAndThenEndsWhereItIs() {
        val f=Fixture()
        f.speakTo(16.0);f.speech.verdict(Verdict.UNKNOWN)
        assertEquals(Step.GO_ON,f.speakTo(25.0))
        f.speakTo(28.0);assertEquals(listOf(true,true),f.asks)
        f.speech.verdict(Verdict.UNKNOWN)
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

    @Test fun twoMinutesIsAnAbsoluteLimitAndTheLastFifteenSecondsWarn() {
        val f=Fixture();f.speakTo(16.0);f.speech.verdict(Verdict.FOR_HER)
        f.speakTo(104.0);assertFalse(f.speech.warning(f.position))
        f.speakTo(106.0);assertTrue(f.speech.warning(f.position))
        assertEquals(Step.END,f.speakTo(130.0))
        assertTrue(f.position<=s(120.0)+3200)
    }

    @Test fun aPauseBeforeFifteenSecondsNeverAsksAndOneAfterAsksOnceWhateverTheAnswer() {
        val early=Fixture();early.speakTo(14.0);assertTrue(early.asks.isEmpty())
        val late=Fixture();late.speakTo(16.4);late.speech.verdict(Verdict.FOR_HER)
        assertEquals(1,late.asks.size)
    }

    @Test fun aSlowAnswerAfterTwentySecondsStillCountsBecauseTheCaptureWentOn() {
        val f=Fixture();f.speakTo(16.0)
        assertEquals(Step.GO_ON,f.speakTo(24.0))
        f.speech.verdict(Verdict.FOR_HER)
        assertEquals(Step.GO_ON,f.speakTo(40.0))
    }

    @Test fun anOldServerKeepsTwentySecondsAndNeverAsks() {
        val f=Fixture(supported=false)
        assertEquals(Step.END,f.speakTo(25.0));assertTrue(f.asks.isEmpty());assertTrue(f.position<=s(20.0)+3200)
    }

    @Test fun aCaptureWithoutAStreamHasNoPlainCommits() {
        val asks=mutableListOf<Boolean>();val speech=HandsFreeLongSpeech({asks.add(it);true},plainCommits=false)
        var position=0
        while(position<s(70.0)){position+=3200;speech.step(position,if(position==s(16.0))4800 else 0,true);if(position==s(17.0))speech.verdict(Verdict.FOR_HER)}
        assertEquals(listOf(true),asks)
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
        f.speakTo(16.0);f.speech.verdict(Verdict.NO_WORDS)
        assertEquals(Step.END,f.speech.step(f.position+3200,0,true))
    }

    @Test fun noNewWordForFourSecondsBeforeTheCheckEndsItEvenWhenTheCheckSaysForHer() {
        val f=Fixture()
        f.speech.heard("não",16000)
        f.speakTo(16.0)
        f.speech.verdict(Verdict.FOR_HER,f.position)
        assertEquals(Step.END,f.speech.step(f.position+3200,0,true))
        assertFalse(f.speech.forHer)
    }

    @Test fun wordsStillArrivingLetTheCheckExtendAsBefore() {
        val f=Fixture()
        f.speech.heard("quero saber",16000)
        f.speakTo(15.0);f.speech.heard("quero saber mais sobre o assunto de hoje",s(14.5))
        f.speakTo(16.0)
        f.speech.verdict(Verdict.FOR_HER,f.position)
        assertEquals(Step.GO_ON,f.speakTo(30.0))
        assertEquals(HandsFreeLongSpeech.ABSOLUTE_SAMPLES,f.speech.limit)
    }

    @Test fun aNotForHerVerdictStillDiscardsWhenNoWordsCameAfterTheFirstOnes() {
        val f=Fixture()
        f.speech.heard("oi",16000);f.speakTo(16.0)
        f.speech.verdict(Verdict.NOT_FOR_HER,f.position)
        assertEquals(Step.DISCARD,f.speech.step(f.position+3200,0,true))
    }
}
