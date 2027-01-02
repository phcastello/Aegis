package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class NodeHandsFreeWordGateTest {

    @Test fun soundWhileTalkingOpensCheckWithoutPausing() {
        val gate = HandsFreeWordGate()
        assertEquals(HandsFreeWordGate.Action.OPEN, gate.onSound(0, playing = true, transcriptionAvailable = true).action)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.onSound(100, playing = true, transcriptionAvailable = true).action)
    }

    @Test fun noiseBeforeHerFirstSoundDoesNothing() {
        val gate = HandsFreeWordGate()
        assertEquals(HandsFreeWordGate.Action.NONE, gate.onSound(0, playing = false, transcriptionAvailable = true).action)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.tick(10_000).action)
    }

    @Test fun onlyAWordPausesHer() {
        val gate = HandsFreeWordGate()
        gate.onSound(0, playing = true, transcriptionAvailable = true)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.onText(HandsFreeHeard.NO_WORD).action)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.onText(HandsFreeHeard.ECHO).action)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.onText(HandsFreeHeard.ACKNOWLEDGEMENT).action)
        assertEquals(HandsFreeWordGate.Action.PAUSE, gate.onText(HandsFreeHeard.WORD).action)
    }

    @Test fun noWordWithinTwoAndAHalfSecondsClosesTheCheck() {
        val gate = HandsFreeWordGate()
        gate.onSound(0, playing = true, transcriptionAvailable = true)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.tick(2_499).action)
        val closed = gate.tick(2_500)
        assertEquals(HandsFreeWordGate.Action.CLOSE, closed.action)
        assertEquals("no_word", closed.reason)
    }

    @Test fun repeatedNoisesAreSpacedOutAndCapped() {
        val gate = HandsFreeWordGate()
        var now = 0L
        val gaps = mutableListOf<Long>()
        repeat(6) {
            gate.onSound(now, playing = true, transcriptionAvailable = true)
            now += HandsFreeWordGate.NO_WORD_MS
            gate.tick(now)
            var next = now
            while (gate.onSound(next, playing = true, transcriptionAvailable = true).action != HandsFreeWordGate.Action.OPEN) next += 10
            gaps += next - now
            now = next
        }
        assertEquals(listOf(250L, 500L, 1_000L, 1_500L, 1_500L, 1_500L), gaps)
        assertTrue(gaps.all { it <= 1_500L })
    }

    @Test fun aWordResetsTheSpacing() {
        val gate = HandsFreeWordGate()
        gate.onSound(0, playing = true, transcriptionAvailable = true)
        gate.tick(2_500)
        gate.onSound(2_750, playing = true, transcriptionAvailable = true)
        gate.onText(HandsFreeHeard.WORD)
        gate.onSound(2_800, playing = true, transcriptionAvailable = true)
        gate.tick(5_300)
        assertEquals(HandsFreeWordGate.Action.OPEN, gate.onSound(5_300 + 250, playing = true, transcriptionAvailable = true).action)
    }

    @Test fun withoutTranscriptionTheOldPauseHappens() {
        val step = HandsFreeWordGate().onSound(0, playing = true, transcriptionAvailable = false)
        assertEquals(HandsFreeWordGate.Action.PAUSE, step.action)
        assertEquals("transcription_unavailable", step.reason)
    }

    @Test fun zeroVolumeFollowsTheSameWordRule() {
        // The gate never reads the volume: at zero there is nothing to duck, and only words count.
        val gate = HandsFreeWordGate()
        assertEquals(HandsFreeWordGate.Action.OPEN, gate.onSound(0, playing = true, transcriptionAvailable = true).action)
        assertEquals(HandsFreeWordGate.Action.NONE, gate.onText(HandsFreeHeard.NO_WORD).action)
        assertEquals(HandsFreeWordGate.Action.PAUSE, gate.onText(HandsFreeHeard.WORD).action)
    }
}
