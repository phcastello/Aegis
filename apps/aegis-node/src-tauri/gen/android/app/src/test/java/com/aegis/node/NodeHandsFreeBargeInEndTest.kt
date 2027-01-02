package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Sustained voice, the end of his speech after a stop, the spacing and the repeated piece, with fake time. */
class NodeHandsFreeBargeInEndTest {
    private fun frame(amplitude: Int) = ShortArray(320) { if (it % 2 == 0) amplitude.toShort() else (-amplitude).toShort() }
    private val NONE = HandsFreeWordGate.Action.NONE

    @Test fun roomNoiseTheClassifierLikesDoesNotKeepTheCommandOpenAfterHisVoiceStopped() {
        for ((relative, ends) in listOf(0.0 to false, 0.06 to true)) {
            val vad = HandsFreeVad(HandsFreeSpeechClassifier { true }, relativeFloor = relative)
            var ended = false
            repeat(50) { ended = vad.process(frame(3000), 320) || ended }
            assertFalse(ended)
            // 2 s of room noise at -30 dB of his voice, classified as speech, with a floor learned at 8 while she spoke.
            repeat(100) { ended = vad.process(frame(100), 320) || ended }
            assertEquals("relative=$relative", ends, ended)
        }
    }

    @Test fun anAttemptJudgedAsEchoOrNotIndependentAddsNoDeafTimeButARealNoiseDoes() {
        val gate = HandsFreeWordGate()
        assertEquals(HandsFreeWordGate.Action.OPEN, gate.onSound(0, true, true).action)
        gate.end(100, counts = false)
        assertEquals(HandsFreeWordGate.Action.OPEN, gate.onSound(100, true, true).action)
        gate.end(200, counts = true)
        assertEquals(NONE, gate.onSound(300, true, true).action)
        assertEquals("spaced_out", gate.onSound(300, true, true).reason)
    }

    @Test fun aSoundKeptThroughTheSpacingIsStillJudgedOnceWhenItEnds() {
        val gate = HandsFreeWordGate()
        gate.onSound(0, true, true); gate.end(100, counts = true)
        assertEquals(NONE, gate.onSound(150, true, true).action)
        assertEquals(HandsFreeWordGate.Action.OPEN, gate.onSound(150, true, true, final = true).action)
    }

    @Test fun sustainedVoiceIsProofButAWordAlreadyHeardAsEchoOutweighsIt() {
        var now = 0L
        val check = HandsFreeRealtimeWordCheck({ now }, { onText -> object : HandsFreeWordSource {
            override fun append(samples: ShortArray, count: Int) {}
            override fun commit() { onText("o tempo hoje") }
            override fun failed() = false
            override fun ready() = true
            override fun close() {}
        } }, { "o tempo hoje vai ficar bom" }, {}, { _, _, _ -> })
        check.begin(ShortArray(1920), true, false)
        repeat(30) { now += 20; check.feed(ShortArray(320), true) }
        check.poll(); check.poll()
        assertEquals(NONE, check.sustained().action)
    }

    @Test fun sustainedVoiceWithNoWordYetPausesHer() {
        var now = 0L
        val check = HandsFreeRealtimeWordCheck({ now }, { _ -> object : HandsFreeWordSource {
            override fun append(samples: ShortArray, count: Int) {}
            override fun commit() {}
            override fun failed() = false
            override fun ready() = true
            override fun close() {}
        } }, { "o tempo hoje vai ficar bom" }, {}, { _, _, _ -> })
        check.begin(ShortArray(1920), true, false)
        repeat(35) { now += 20; check.feed(ShortArray(320), true) }
        assertEquals(HandsFreeWordGate.Action.NONE, check.sustained().action)
        repeat(15) { now += 20; check.feed(ShortArray(320), true) }
        val step = check.sustained()
        assertEquals(HandsFreeWordGate.Action.PAUSE, step.action)
        assertEquals("sustained_voice", step.reason)
    }

    @Test fun voiceRunNeedsAboutSixHundredMillisecondsAndDensity() {
        val bark = HandsFreeVoiceRun(); repeat(20) { bark.add(true) }; repeat(10) { bark.add(false) }
        assertFalse(bark.sustained())
        val question = HandsFreeVoiceRun(); repeat(34) { question.add(true) }
        assertTrue(question.sustained())
        val holes = HandsFreeVoiceRun(); repeat(10) { repeat(3) { holes.add(true) }; repeat(10) { holes.add(false) } }
        assertFalse(holes.sustained())
    }

    @Test fun anIncompleteFirstPieceBeforeTheFullRepetitionIsDroppedButOnPurposeRepeatsStay() {
        assertEquals("Que horas a loja abriria?", HandsFreeRepeatedPiece.drop("Abriria. Que horas a loja abriria?"))
        assertEquals("Não, não, não.", HandsFreeRepeatedPiece.drop("Não, não, não."))
        assertEquals("Sim. Sim.", HandsFreeRepeatedPiece.drop("Sim. Sim."))
        assertEquals("Liga a luz 1. Liga a luz 2 agora.", HandsFreeRepeatedPiece.drop("Liga a luz 1. Liga a luz 2 agora."))
        assertEquals("Qual é a hora? Que dia é hoje?", HandsFreeRepeatedPiece.drop("Qual é a hora? Que dia é hoje?"))
    }
}
