package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** The real check, gate and word rules with a fake transcription and a fake clock. */
class NodeHandsFreeWordCheckTest {
    /** A fake provider: every commit is answered at once with [reply], or never when [silent]. */
    private class Source(val onText: (String) -> Unit) : HandsFreeWordSource {
        var failed = false; var closed = false; var appended = 0; var ready = true; var silent = false
        var reply: (Int) -> String = { "" }
        val commitsAtMs = mutableListOf<Int>()
        override fun append(samples: ShortArray, count: Int) { appended += count }
        override fun commit() { commitsAtMs.add(appended / 16); if (!silent) onText(reply(commitsAtMs.size)) }
        override fun failed() = failed
        override fun ready() = ready
        override fun close() { closed = true }
    }
    private class Rig(val spoken: String = "o tempo hoje vai ficar bom") {
        var now = 0L
        val sources = mutableListOf<Source>()
        var canOpen = true
        val ducks = mutableListOf<Boolean>()
        val records = mutableListOf<Triple<String, Long, Long>>()
        val check = HandsFreeRealtimeWordCheck({ now }, { onText ->
            if (!canOpen) null else Source(onText).also { sources.add(it) }
        }, { spoken }, { ducks.add(it) }, { r, f, d -> records.add(Triple(r, f, d)) })
        val prefix = ShortArray(1920)
        val frame = ShortArray(320)
        fun begin(independent: Boolean = true) = check.begin(prefix, independent, false)
        fun at(ms: Long) { now = ms }
        /** Answer of the next commit. */
        fun replies(vararg texts: String) { sources.last().reply = { n -> texts.getOrElse(n - 1) { "" } } }
        /** Real time: [ms] of his sound, one 20 ms frame per tick, polling after each; returns the first non-NONE step. */
        fun sound(ms: Int, independent: Boolean = true): HandsFreeWordGate.Step {
            repeat(ms / 20) {
                now += 20; check.feed(frame, independent)
                val step = check.poll(); if (step.action != HandsFreeWordGate.Action.NONE) return step
            }
            return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        }
        /** His sound ended: the tail commit (if any) is sent and polled. */
        fun settle(): HandsFreeWordGate.Step {
            check.soundEnded()
            repeat(3) { val s = check.poll(); if (s.action != HandsFreeWordGate.Action.NONE) return s }
            return check.poll()
        }
    }
    private val NONE = HandsFreeWordGate.Action.NONE
    private val PAUSE = HandsFreeWordGate.Action.PAUSE
    private val CLOSE = HandsFreeWordGate.Action.CLOSE

    @Test fun sustainedVoiceWaitsForTheFirstAnswerOrNineHundredMillisecondsAndNeverOverridesHerOwnWords() {
        val rig = Rig()
        rig.begin(); rig.sound(300)
        assertEquals(NONE, rig.check.sustained().action)
        // The first answer (empty) came at 500 ms: nothing was said that is hers, so continuous voice may stop her.
        rig.sound(300)
        assertEquals(PAUSE, rig.check.sustained().action)
        // Her own words in the first answer outweigh the sound.
        val echo = Rig(); echo.begin(); echo.replies("o tempo hoje"); echo.sound(600)
        assertEquals(NONE, echo.check.sustained().action)
        // No answer at all: after 900 ms it is allowed.
        val mute = Rig(); mute.begin(); mute.sources.last().silent = true
        mute.sound(600); assertEquals(NONE, mute.check.sustained().action)
        mute.at(mute.now + 400); assertEquals(PAUSE, mute.check.sustained().action)
    }

    @Test fun windForTenSecondsNeverPausesCommitsOnTheScheduleAndNeverOpensMoreThanOnce() {
        val rig = Rig()
        assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
        assertEquals(listOf(true), rig.ducks)
        assertEquals(NONE, rig.sound(2_400).action)
        // 500, 900, 1400 and 2000 ms of his sound, plus the 120 ms pre-roll that is sent but not counted.
        assertEquals(listOf(620, 1_020, 1_520, 2_120), rig.sources[0].commitsAtMs)
        assertEquals(CLOSE, rig.sound(200).action)
        assertEquals(listOf(true, false), rig.ducks)
        assertTrue(rig.sources[0].closed)
        assertEquals("no_word", rig.records.last().first)
        // The wind goes on: sounds inside the spacing window are ignored, so no session per frame.
        rig.at(rig.now + 100); assertEquals(HandsFreeCheckStart.IGNORE, rig.begin())
        assertEquals(1, rig.sources.size)
    }

    @Test fun dogBarkingEveryTwoSecondsOpensABoundedNumberOfChecksAndStaysSpaced() {
        val rig = Rig()
        var opened = 0
        for (bark in 0 until 30) {
            rig.at(bark * 2000L)
            if (rig.begin() == HandsFreeCheckStart.CHECKING) {
                opened++
                rig.replies("[barking]")
                rig.sound(400)
                assertEquals(CLOSE, rig.settle().action)
            }
        }
        // Barks 2 s apart are all farther than the 1.5 s cap, so each opens one short session and none stays open.
        assertEquals(30, opened)
        assertTrue(rig.sources.all { it.closed })
        assertEquals(opened, rig.sources.size)
        assertTrue(HandsFreeWordGate.MAX_SPACING_MS <= 1_500L)
        // 1.5 s after the last bark the listener hears a clear voice again.
        rig.at(58_400 + 1_500); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
    }

    @Test fun phoneVibrationOrDescribedSoundsNeverPause() {
        val rig = Rig(); rig.begin(); rig.replies("*bzzz*", "(vibração)", " . ")
        assertEquals(NONE, rig.sound(1_500).action)
        assertEquals(3, rig.sources[0].commitsAtMs.size)
        assertFalse(rig.sources[0].closed)
    }

    @Test fun soundLabelsAndStretchedVocalisationsFromTheProviderNeverPause() {
        val rig = Rig(); rig.begin(); rig.replies("Aplausos", "Aaah!", "Eeeeeh.")
        assertEquals(NONE, rig.sound(1_500).action)
        assertEquals(CLOSE, rig.sound(1_000).action)
    }

    @Test fun ahamAloneDoesNotPauseButAhamWithWordsDoes() {
        val rig = Rig(); rig.begin(); rig.replies("Aham.", "Aham, espera")
        assertEquals(NONE, rig.sound(800).action)
        val step = rig.sound(200)
        assertEquals(PAUSE, step.action); assertEquals("word", step.reason)
    }

    @Test fun ahamThenSilenceEndsAsAcknowledgementNotAWord() {
        val rig = Rig(); rig.begin(); rig.replies("uhum")
        rig.sound(600)
        val step = rig.settle()
        assertEquals(CLOSE, step.action); assertEquals("acknowledgement", rig.records.last().first)
    }

    @Test fun paraPausesAtTheFirstCommitWithTimesRecordedAndDuckReleased() {
        val rig = Rig(); rig.at(1000); rig.begin(); rig.replies("Pera.")
        val step = rig.sound(600)
        assertEquals(PAUSE, step.action)
        // The commit left at 500 ms of sound; the answer was judged on the next frame.
        assertEquals(Triple("word", 500L, 520L), rig.records.last())
        assertEquals(listOf(620), rig.sources[0].commitsAtMs)
        assertEquals(listOf(true, false), rig.ducks)
        assertTrue(rig.sources[0].closed)
    }

    @Test fun esperaNaoEIssoPausesAtTheFirstCommitNotTheEndOfTheSentence() {
        val rig = Rig(); rig.begin(); rig.replies("Espera, não é isso.")
        assertEquals(PAUSE, rig.sound(2_000).action)
        assertEquals(1, rig.sources[0].commitsAtMs.size)
        assertEquals(NONE, rig.check.poll().action)   // after the pause the check is over
    }

    @Test fun aWordSheIsAlsoSayingIsEchoUnlessTheCancellerSaysItIsHis() {
        val echo = Rig("agora vai chover forte"); echo.begin(independent = false); echo.replies("chover", "chover espera")
        assertEquals(NONE, echo.sound(800, independent = false).action)
        assertEquals(PAUSE, echo.sound(200, independent = false).action)   // a different word wins
        val his = Rig("agora vai chover forte"); his.begin(independent = true); his.replies("chover")
        assertEquals(PAUSE, his.sound(600).action)
    }

    @Test fun herOwnVoiceAsEchoNeverPausesAndIsRecordedAsEcho() {
        val rig = Rig("o tempo hoje vai ficar bom"); rig.begin(independent = false); rig.replies("o tempo hoje", "vai ficar")
        assertEquals(CLOSE, rig.sound(2_600, independent = false).action)
        assertEquals("echo", rig.records.last().first)
    }

    @Test fun tvTalkingInTheRoomPausesLikeAnyWordBecauseItIsNotHerText() {
        val rig = Rig(); rig.begin(); rig.replies("notícia de última hora")
        assertEquals(PAUSE, rig.sound(600).action)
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
        val rig = Rig(); rig.begin(); rig.sources[0].failed = true
        val step = rig.sound(20)
        assertEquals(PAUSE, step.action); assertEquals("transcription_unavailable", step.reason)
        assertEquals(listOf(true, false), rig.ducks)
    }

    @Test fun secondInterruptionRightAfterTheFirstChecksAgainAtOnce() {
        val rig = Rig(); rig.begin(); rig.replies("para"); assertEquals(PAUSE, rig.sound(600).action)
        rig.at(rig.now + 100); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
        rig.replies("não"); assertEquals(PAUSE, rig.sound(600).action)
        assertEquals(2, rig.sources.size)
    }

    @Test fun noiseWhileSheThinksHasNothingToLowerOrCancelAndStillClosesCleanly() {
        val rig = Rig(spoken = ""); rig.begin()
        assertEquals(CLOSE, rig.sound(2_600).action)
        assertEquals(listOf(true, false), rig.ducks)
    }

    @Test fun zeroVolumeOnlyWordsCountSoNoiseClosesAndAWordPauses() {
        val rig = Rig(spoken = "")
        rig.begin(); rig.replies("[vento]"); assertEquals(CLOSE, rig.sound(2_600).action)
        rig.at(5_000); rig.begin(); rig.replies("espera"); assertEquals(PAUSE, rig.sound(600).action)
    }

    @Test fun soundEndingBeforeTheFirstCommitSendsOneCommitAtItsEnd() {
        val rig = Rig(); rig.begin(); rig.replies("")
        rig.sound(300)
        assertEquals(CLOSE, rig.settle().action)
        assertEquals(listOf(420), rig.sources[0].commitsAtMs)
    }

    @Test fun aShortSoundIsPaddedWithSilenceUpToTheMinimumOfNewAudio() {
        val rig = Rig(); rig.begin(); rig.replies("Pera.")
        rig.sound(200)
        assertEquals(PAUSE, rig.settle().action)
        assertEquals(listOf(350), rig.sources[0].commitsAtMs)   // 120 pre-roll + 200 sound + 30 of padding
    }

    @Test fun lessThanThreeHundredMillisecondsOfAudioSendsNoCommitAndEndsWithoutAWord() {
        val rig = Rig(); rig.begin(); rig.sound(100)
        assertEquals(CLOSE, rig.settle().action)
        assertTrue(rig.sources[0].commitsAtMs.isEmpty())
    }

    @Test fun theTailAfterTheLastCommitIsAskedOnceWhenItIsRealSound() {
        val rig = Rig(); rig.begin(); rig.replies("", "Para.")
        rig.sound(700)
        assertEquals(PAUSE, rig.settle().action)
        assertEquals(2, rig.sources[0].commitsAtMs.size)
        val tiny = Rig(); tiny.begin(); tiny.sound(540)
        assertEquals(CLOSE, tiny.settle().action)
        assertEquals(1, tiny.sources[0].commitsAtMs.size)   // 40 ms after the first commit is not worth another
    }

    @Test fun anAnswerThatNeverComesFallsBackToPause() {
        val rig = Rig(); rig.begin(); rig.sources[0].silent = true
        rig.sound(300); rig.check.soundEnded(); rig.check.poll()
        val sent = rig.now
        rig.at(sent + 1_199); assertEquals(NONE, rig.check.poll().action)
        rig.at(sent + 1_200); assertEquals(PAUSE, rig.check.poll().action)
        val mid = Rig(); mid.begin(); mid.sources[0].silent = true
        assertEquals(PAUSE, mid.sound(1_800).action)
    }

    @Test fun aLateReadyConnectionCommitsOnceAndStillKeepsThreeHundredFiftyMillisecondsBetweenCommits() {
        val rig = Rig(); rig.begin(); rig.sources[0].ready = false
        assertEquals(NONE, rig.sound(700).action)
        rig.sources[0].ready = true
        assertEquals(NONE, rig.sound(500).action)
        assertEquals(listOf(840, 1_200), rig.sources[0].commitsAtMs)
    }

    @Test fun aShortSoundThatEndsBeforeTheSessionIsReadyWaitsForReadyInsteadOfFailingIt() {
        val rig = Rig(); rig.begin(); rig.replies("Pera."); rig.sources[0].ready = false
        rig.sound(300); rig.check.soundEnded()
        assertEquals(NONE, rig.check.poll().action)
        assertTrue(rig.sources[0].commitsAtMs.isEmpty())
        rig.at(rig.now + 100); rig.sources[0].ready = true
        assertEquals(PAUSE, rig.settle().action)
        assertEquals(1, rig.sources[0].commitsAtMs.size)
    }

    @Test fun framesAreSentToTheTranscriptionIncludingThePreRoll() {
        val rig = Rig(); rig.begin(); rig.check.feed(ShortArray(320), true)
        assertEquals(1920 + 320, rig.sources[0].appended)
    }

    @Test fun textIsNeverKeptInTheRecords() {
        val rig = Rig(); rig.begin(); rig.replies("minha senha secreta"); rig.sound(600)
        assertFalse(rig.records.toString().contains("senha"))
    }

    // A connection that is accepted but never ready must not take the pause away from him.
    @Test fun stalledConnectionWithALongSentencePausesAtTheReadyBoundNotTheNoWordTick() {
        val rig = Rig(); rig.begin(); rig.sources[0].ready = false
        assertEquals(NONE, rig.sound(1_180).action)
        val step = rig.sound(20)
        assertEquals(PAUSE, step.action); assertEquals("transcription_unavailable", step.reason)
        assertTrue(rig.sources[0].commitsAtMs.isEmpty())
    }

    @Test fun stalledConnectionWithAShortParaPausesAtOnceWhenHisSoundEnds() {
        val rig = Rig(); rig.begin(); rig.sources[0].ready = false
        rig.at(1_200); assertEquals(PAUSE, rig.settle().action)
    }

    @Test fun stalledMemorySurvivesARebuiltCheckBecauseItIsShared() {
        val shared = java.util.concurrent.atomic.AtomicLong(0)
        var now = 0L
        fun make() = HandsFreeRealtimeWordCheck({ now }, { object : HandsFreeWordSource {
            override fun append(samples: ShortArray, count: Int) = Unit
            override fun commit() = Unit
            override fun failed() = false
            override fun ready() = false
            override fun close() = Unit
        } }, { "" }, {}, { _, _, _ -> }, unavailableUntil = shared)
        val first = make(); first.begin(ShortArray(320), true, false); now = 1_100; assertEquals(NONE, first.poll().action)
        now = 1_200; assertEquals(PAUSE, first.poll().action)
        now = 1_300
        assertEquals(HandsFreeCheckStart.PAUSE, make().begin(ShortArray(320), true, false))
        // Late is not broken: words are checked again soon, not a minute later.
        now = 6_300
        assertEquals(HandsFreeCheckStart.CHECKING, make().begin(ShortArray(320), true, false))
    }

    @Test fun spacingCountsFromTheEndOfHisSoundNotTheEndOfTheWait() {
        val rig = Rig(); rig.begin(); rig.sound(400)
        assertEquals(400L, rig.now)
        assertEquals(CLOSE, rig.settle().action)
        // The sound ended at 400 ms: the 250 ms spacing is over at 1100 ms whatever the wait took.
        rig.at(1_100); assertEquals(HandsFreeCheckStart.CHECKING, rig.begin())
    }

    @Test fun framesMostlyNotHisKeepTheEchoRuleEvenWhenTheOnsetSaidHis() {
        val rig = Rig("agora vai chover forte"); rig.begin(independent = true); rig.replies("chover")
        assertEquals(NONE, rig.sound(600, independent = false).action)
    }

    @Test fun answersAreJudgedAloneAndJoinedWhenTheEvidenceTurnsToHis() {
        val rig = Rig("agora vai chover forte"); rig.begin(independent = false); rig.replies("chover", "", "[som]")
        assertEquals(NONE, rig.sound(500, independent = false).action)
        assertEquals(NONE, rig.sound(800, independent = true).action)
        // By the third answer most frames are his: the earlier "chover" and this piece together are his word.
        assertEquals(PAUSE, rig.sound(200, independent = true).action)
    }

    @Test fun threeOfHerWordsInARowAreEchoEvenWhenItLooksLikeHis() {
        val rig = Rig("agora vai chover forte hoje"); rig.begin(independent = true); rig.replies("vai chover forte", "vai chover forte espera")
        assertEquals(NONE, rig.sound(800).action)
        assertEquals(PAUSE, rig.sound(200).action)
    }
}
