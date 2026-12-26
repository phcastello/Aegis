package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** The real check, gate and word rules with a fake transcription and a fake clock. */
class NodeHandsFreeWordCheckTest {
    private class Source : HandsFreeWordSource {
        var failed = false; var committed = false; var closed = false; var final: String? = ""; var appended = 0
        var ready = true
        override fun append(samples: ShortArray, count: Int) { appended += count }
        override fun commit() { committed = true }
        override fun failed() = failed
        override fun ready() = ready
        override fun finalText() = if (failed || !committed) null else final
        override fun close() { closed = true }
    }
    private class Rig(val spoken: String = "o tempo hoje vai ficar bom") {
        var now = 0L
        val sources = mutableListOf<Source>()
        var emit: (String) -> Unit = {}
        var canOpen = true
        val ducks = mutableListOf<Boolean>()
        val records = mutableListOf<Triple<String, Long, Long>>()
        val check = HandsFreeRealtimeWordCheck({ now }, { onText ->
            if (!canOpen) null else Source().also { sources.add(it); emit = onText }
        }, { spoken }, { ducks.add(it) }, { r, f, d -> records.add(Triple(r, f, d)) })
        val prefix = ShortArray(1920)
        fun begin(independent: Boolean = true) = check.begin(prefix, independent)
        fun at(ms: Long) { now = ms }
        /** His sound ended: commit, then the final is polled without blocking. */
        fun settle(): HandsFreeWordGate.Step { check.soundEnded(); return check.poll() }
    }
    private val NONE = HandsFreeWordGate.Action.NONE
    private val PAUSE = HandsFreeWordGate.Action.PAUSE
    private val CLOSE = HandsFreeWordGate.Action.CLOSE

    @Test fun windForTenSecondsNeverPausesAndNeverOpensMoreThanOnce() {
        val rig = Rig()
        assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
        assertEquals(listOf(true), rig.ducks)
        rig.at(2400); assertEquals(NONE, rig.check.poll().action)
        rig.at(2500); assertEquals(CLOSE, rig.check.poll().action)
        assertEquals(listOf(true, false), rig.ducks)
        assertTrue(rig.sources[0].closed)
        assertEquals("no_word", rig.records.last().first)
        // The wind goes on: sounds inside the spacing window are ignored, so no session per frame.
        rig.at(2600); assertEquals(HandsFreeCheckStart.IGNORE, rig.begin())
        assertEquals(1, rig.sources.size)
    }

    @Test fun dogBarkingEveryTwoSecondsOpensABoundedNumberOfChecksAndStaysSpaced() {
        val rig = Rig()
        var opened = 0
        for (bark in 0 until 30) {
            rig.at(bark * 2000L)
            if (rig.begin() == HandsFreeCheckStart.CHECKING) {
                opened++
                rig.emit("[barking]")
                rig.at(bark * 2000L + 400)
                assertEquals(CLOSE, rig.settle().action)
            }
        }
        // Barks 2 s apart are all farther than the 1.5 s cap, so each opens one short session and none stays open.
        assertEquals(30, opened)
        assertTrue(rig.sources.all { it.closed })
        assertEquals(opened, rig.sources.size)
        assertTrue(HandsFreeWordGate.MAX_SPACING_MS <= 1_500L)
        // 1.5 s after the last bark the listener hears a clear voice again.
        rig.at(60_000 + 400 + 1_500); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
    }

    @Test fun phoneVibrationOrDescribedSoundsNeverPause() {
        val rig = Rig(); rig.begin()
        rig.emit("*bzzz*"); rig.emit("(vibração)"); rig.emit(" . ")
        rig.at(300); assertEquals(NONE, rig.check.poll().action)
        assertFalse(rig.sources[0].closed)
    }

    @Test fun ahamAloneDoesNotPauseButAhamWithWordsDoes() {
        val rig = Rig(); rig.begin()
        rig.emit("Aham."); rig.at(400); assertEquals(NONE, rig.check.poll().action)
        rig.emit("Aham, espera"); rig.at(800)
        val step = rig.check.poll()
        assertEquals(PAUSE, step.action); assertEquals("word", step.reason)
    }

    @Test fun ahamThenSilenceEndsAsAcknowledgementNotAWord() {
        val rig = Rig(); rig.begin(); rig.emit("uhum"); rig.at(500)
        rig.check.poll(); rig.sources[0].final = "uhum"
        val step = rig.settle()
        assertEquals(CLOSE, step.action); assertEquals("acknowledgement", rig.records.last().first)
    }

    @Test fun paraPausesAtTheFirstPartialWithTimesRecordedAndDuckReleased() {
        val rig = Rig(); rig.at(1000); rig.begin()
        rig.at(1450); rig.emit("para")
        rig.at(1460); val step = rig.check.poll()
        assertEquals(PAUSE, step.action)
        assertEquals(Triple("word", 450L, 460L), rig.records.last())
        assertEquals(listOf(true, false), rig.ducks)
        assertTrue(rig.sources[0].closed)
    }

    @Test fun esperaNaoEIssoPausesOnTheFirstWordNotTheEndOfTheSentence() {
        val rig = Rig(); rig.begin()
        rig.emit("espera"); rig.at(300)
        assertEquals(PAUSE, rig.check.poll().action)
        assertEquals(NONE, rig.check.poll().action)   // after the pause the check is over
    }

    @Test fun aWordSheIsAlsoSayingIsEchoUnlessTheCancellerSaysItIsHis() {
        val echo = Rig("agora vai chover forte"); echo.begin(independent = false)
        echo.emit("chover"); echo.at(300); assertEquals(NONE, echo.check.poll().action)
        echo.emit("chover espera"); echo.at(600); assertEquals(PAUSE, echo.check.poll().action)   // a different word wins
        val his = Rig("agora vai chover forte"); his.begin(independent = true)
        his.emit("chover"); his.at(300); assertEquals(PAUSE, his.check.poll().action)
    }

    @Test fun herOwnVoiceAsEchoNeverPausesAndIsRecordedAsEcho() {
        val rig = Rig("o tempo hoje vai ficar bom"); rig.begin(independent = false)
        rig.emit("o tempo hoje"); rig.at(2500)
        assertEquals(CLOSE, rig.check.poll().action)
        assertEquals("echo", rig.records.last().first)
    }

    @Test fun tvTalkingInTheRoomPausesLikeAnyWordBecauseItIsNotHerText() {
        val rig = Rig(); rig.begin(); rig.emit("notícia de última hora"); rig.at(500)
        assertEquals(PAUSE, rig.check.poll().action)
    }

    @Test fun transcriptionOfflineFallsBackToThePresentPauseAndKeepsItForAMinute() {
        val rig = Rig(); rig.canOpen = false
        assertEquals(HandsFreeCheckStart.PAUSE, rig.begin())
        assertEquals("transcription_unavailable", rig.records.last().first)
        rig.canOpen = true; rig.at(30_000)
        assertEquals(HandsFreeCheckStart.PAUSE, rig.begin())
        assertEquals(0, rig.sources.size)
        rig.at(60_001); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
    }

    @Test fun socketFailingMidCheckPausesSoHeCanStillInterrupt() {
        val rig = Rig(); rig.begin(); rig.sources[0].failed = true; rig.at(200)
        val step = rig.check.poll()
        assertEquals(PAUSE, step.action); assertEquals("transcription_unavailable", step.reason)
        assertEquals(listOf(true, false), rig.ducks)
    }

    @Test fun secondInterruptionRightAfterTheFirstChecksAgainAtOnce() {
        val rig = Rig(); rig.begin(); rig.emit("para"); rig.at(300); assertEquals(PAUSE, rig.check.poll().action)
        rig.at(400); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
        rig.emit("não"); rig.at(700); assertEquals(PAUSE, rig.check.poll().action)
        assertEquals(2, rig.sources.size)
    }

    @Test fun noiseWhileSheThinksHasNothingToLowerOrCancelAndStillClosesCleanly() {
        val rig = Rig(spoken = ""); rig.begin(); rig.at(2500)
        assertEquals(CLOSE, rig.check.poll().action)
        assertEquals(listOf(true, false), rig.ducks)
    }

    @Test fun zeroVolumeOnlyWordsCountSoNoiseClosesAndAWordPauses() {
        val rig = Rig(spoken = "")
        rig.begin(); rig.emit("[vento]"); rig.at(2500); assertEquals(CLOSE, rig.check.poll().action)
        rig.at(5000); rig.begin(); rig.emit("espera"); rig.at(5300); assertEquals(PAUSE, rig.check.poll().action)
    }

    @Test fun endOfHisSoundWithNoWordAsksTheTranscriptionOnceAndClosesTheCheck() {
        val rig = Rig(); rig.begin(); rig.sources[0].final = ""
        val step = rig.settle()
        assertTrue(rig.sources[0].committed); assertEquals(CLOSE, step.action)
    }

    @Test fun endOfHisSoundWithAFinalWordPauses() {
        val rig = Rig(); rig.begin(); rig.sources[0].final = "Para."
        assertEquals(PAUSE, rig.settle().action)
    }

    @Test fun aFinalThatNeverComesFallsBackToPause() {
        val rig = Rig(); rig.begin(); rig.sources[0].final = null
        rig.check.soundEnded(); rig.at(1_000); assertEquals(NONE, rig.check.poll().action)
        rig.at(1_200); assertEquals(PAUSE, rig.check.poll().action)
    }

    @Test fun framesAreSentToTheTranscriptionIncludingThePreRoll() {
        val rig = Rig(); rig.begin(); rig.check.feed(ShortArray(320), true)
        assertEquals(1920 + 320, rig.sources[0].appended)
    }

    @Test fun textIsNeverKeptInTheRecords() {
        val rig = Rig(); rig.begin(); rig.emit("minha senha secreta"); rig.at(300); rig.check.poll()
        assertFalse(rig.records.toString().contains("senha"))
    }

    // A connection that is accepted but never ready must not take the pause away from him.
    @Test fun stalledConnectionWithALongSentencePausesAtTheReadyBoundNotTheNoWordTick() {
        val rig = Rig(); rig.begin(); rig.sources[0].ready = false
        rig.at(800); assertEquals(NONE, rig.check.poll().action)
        rig.at(900)
        val step = rig.check.poll()
        assertEquals(PAUSE, step.action); assertEquals("transcription_unavailable", step.reason)
    }

    @Test fun stalledConnectionWithAShortParaPausesAtOnceWhenHisSoundEnds() {
        val rig = Rig(); rig.begin(); rig.sources[0].ready = false
        rig.at(1_000); assertEquals(PAUSE, rig.settle().action)
    }

    @Test fun stalledMemorySurvivesARebuiltCheckBecauseItIsShared() {
        val shared = java.util.concurrent.atomic.AtomicLong(0)
        var now = 0L; val ready = false
        fun make() = HandsFreeRealtimeWordCheck({ now }, { object : HandsFreeWordSource {
            override fun append(samples: ShortArray, count: Int) = Unit
            override fun commit() = Unit
            override fun failed() = false
            override fun ready() = ready
            override fun finalText(): String? = null
            override fun close() = Unit
        } }, { "" }, {}, { _, _, _ -> }, unavailableUntil = shared)
        val first = make(); first.begin(ShortArray(320), true); now = 900; first.poll()
        now = 1_000
        assertEquals(HandsFreeCheckStart.PAUSE, make().begin(ShortArray(320), true))
    }

    @Test fun spacingCountsFromTheEndOfHisSoundNotTheEndOfTheWait() {
        val rig = Rig(); rig.begin(); rig.at(400); rig.check.soundEnded()
        rig.at(1_100); rig.sources[0].final = ""
        assertEquals(CLOSE, rig.check.poll().action)
        // 650 ms after the sound ended the 250 ms spacing is already over.
        rig.at(1_100); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
    }

    @Test fun framesMostlyNotHisKeepTheEchoRuleEvenWhenTheOnsetSaidHis() {
        val rig = Rig("agora vai chover forte"); rig.begin(independent = true)
        repeat(10) { rig.check.feed(ShortArray(320), false) }
        rig.emit("chover"); rig.at(300); assertEquals(NONE, rig.check.poll().action)
    }

    @Test fun threeOfHerWordsInARowAreEchoEvenWhenItLooksLikeHis() {
        val rig = Rig("agora vai chover forte hoje"); rig.begin(independent = true)
        repeat(10) { rig.check.feed(ShortArray(320), true) }
        rig.emit("vai chover forte"); rig.at(300); assertEquals(NONE, rig.check.poll().action)
        assertEquals(PAUSE, run { rig.emit("vai chover forte espera"); rig.check.poll() }.action)
    }
}
