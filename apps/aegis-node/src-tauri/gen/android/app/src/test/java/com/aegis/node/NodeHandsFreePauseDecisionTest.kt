package com.aegis.node

import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CompletableFuture

/** Runs the real decision wiring against a fake clock: sleeping only advances time. */
class NodeHandsFreePauseDecisionTest {
    private class Rig {
        var now = 0L
        var voiceUntil = 0L
        var completeAt = Long.MAX_VALUE
        var hasClip = true
        var answerAt = Long.MAX_VALUE
        var answer: VoiceInterruptionDecision? = VoiceInterruptionDecision(VoiceInterruptionDisposition.RESUME)
        var answerFails = false
        var ownedUntil = Long.MAX_VALUE
        var endedAt = Long.MAX_VALUE
        var classifyThrows = false
        val calls = mutableListOf<String>()
        var wav = ByteArray(8) { 1 }
        var guardMs = HandsFreePauseDecision.CAPTURE_GUARD_MS
        private val future = CompletableFuture<VoiceInterruptionDecision?>()
        var sink: HandsFreePcmSink? = null

        private fun tick() {
            if (now >= answerAt && !future.isDone) {
                if (answerFails) future.completeExceptionally(IllegalStateException("down")) else future.complete(answer)
            }
        }

        private val capture = object : PauseCapture {
            override fun isComplete() = now >= completeAt
            override fun lastVoiceAt() = if (voiceUntil > 0) minOf(now, voiceUntil) else null
            override fun guardMs() = guardMs
            // A capture still running has nothing to hand over.
            override fun take() = if (hasClip && now >= completeAt) BargeInCommand(wav, HandsFreeTurnLatency(clock = { 0L })) else null
            override fun release(): Boolean { calls.add("release@$now"); return true }
        }

        private val host = object : PauseHost {
            override fun owns() = now < ownedUntil
            override fun resume(released: Boolean, reason: String): Boolean {
                calls.add("resume:$reason@$now"); return sink?.resumePlayback() ?: true
            }
            override fun stop(reason: String) { if (owns()) calls.add("stop:$reason@$now") }
            override fun replace(command: BargeInCommand, prepared: PreparedVoiceInterruption) {
                if (owns()) calls.add("replace@$now")
            }
            override fun record(outcome: String, reason: String) { calls.add("record:$outcome:$reason") }
            override fun end() { calls.add("end@$now") }
            override fun rearm() { calls.add("rearm@$now") }
            override fun answerEnded() = now >= endedAt
        }

        fun run() = HandsFreePauseDecision(
            { now }, { now += it; tick() }, capture, { if (classifyThrows) throw IllegalStateException("no thread") else future }, host
        ).run()
    }

    private val replace = VoiceInterruptionDecision(
        VoiceInterruptionDisposition.REPLACE,
        PreparedVoiceInterruption(VoiceInterruptionContext("v", "c", null, null, null), "t", "r")
    )
    private val stop = VoiceInterruptionDecision(VoiceInterruptionDisposition.STOP)

    private fun Rig.at(prefix: String) = calls.firstOrNull { it.startsWith(prefix) }?.substringAfter('@')?.toLong()

    @Test fun noiseOnlyResumesWithinTwoSecondsOfTheSound() {
        val rig = Rig().apply { voiceUntil = 0 }
        rig.run()
        val at = rig.at("resume:noise_only")!!
        assertTrue("resumed at $at", at in 2_000L..2_100L)
        assertTrue(rig.calls.last().startsWith("rearm"))
    }

    // The word check pauses her about 2 s after the first sound; that old voice must not read as noise.
    @Test fun aShortParaPausedLongAfterHisFirstSoundIsNotTakenAsNoise() {
        val rig = Rig().apply { now = 5_000; voiceUntil = 3_000; completeAt = 5_900; answerAt = 6_000; answer = stop }
        rig.run()
        assertNull(rig.at("resume:noise_only"))
        assertNotNull(rig.at("stop:stop_requested"))
    }

    @Test fun shortAhamResumesAsSoonAsTheClassifierSaysSo() {
        val rig = Rig().apply { voiceUntil = 400; completeAt = 1_000; answerAt = 2_000 }
        rig.run()
        assertEquals(listOf("release@2000", "resume:classifier_resume@2000", "end@2000", "rearm@2000"), rig.calls)
    }

    @Test fun sheStaysQuietWhileHeSpeaksTwelveSecondsThenDecidesFromWhenHeStops() {
        val rig = Rig().apply { voiceUntil = 12_000; completeAt = 12_500; answerAt = 13_000; answer = stop }
        rig.run()
        assertNull("no resume while he speaks", rig.at("resume"))
        assertEquals(13_000L, rig.at("stop:stop_requested"))
    }

    @Test fun slowClassifierMakesHerContinueFourSecondsAfterHeStops() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 1_000 + 9_000 }
        rig.run()
        assertEquals(5_000L, rig.at("resume:decide_timeout"))
        assertEquals(1, rig.calls.count { it.startsWith("resume") })
        assertEquals(1, rig.calls.count { it.startsWith("rearm") })
    }

    @Test fun failedClassifierResumesAtOnce() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 1_500; answerFails = true }
        rig.run()
        assertEquals(1_500L, rig.at("resume:decision_error"))
    }

    @Test fun aLongSpeechForHerIsDeliveredWhole() {
        val rig = Rig().apply { voiceUntil = 45_000; completeAt = 45_500; guardMs = 122_000; answerAt = 46_000; answer = replace }
        rig.run()
        assertEquals(46_000L, rig.at("replace"))
        assertNull(rig.at("resume:utterance_empty"))
    }

    @Test fun aSpeechAtTheTwoMinuteLimitIsDeliveredNotDropped() {
        val rig = Rig().apply { voiceUntil = 120_000; completeAt = 120_000; guardMs = 122_000; answerAt = 121_000; answer = replace }
        rig.run()
        assertNull(rig.at("resume:utterance_empty"))
        assertNotNull(rig.at("replace"))
    }

    @Test fun aLongCommandKeepsItsLateAnswerLongerThanAShortOne() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 50_000; answer = stop; wav = ByteArray(44 + 32_000 * 90) }
        rig.run()
        assertEquals(50_000L, rig.at("stop:late_stop_requested"))
    }

    @Test fun aPlainCaptureWithoutAVerdictStillGivesUpAtTheOldGuard() {
        val rig = Rig().apply { voiceUntil = 100_000; completeAt = Long.MAX_VALUE }
        rig.run()
        assertEquals(22_000L, rig.at("resume:utterance_empty"))
    }

    @Test fun emptyCaptureResumesAtOnce() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; hasClip = false }
        rig.run()
        assertEquals(1_000L, rig.at("resume:utterance_empty"))
    }

    @Test fun lateStopStillStopsHerAndNeverRearms() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 8_000; answer = stop }
        rig.run()
        assertEquals(5_000L, rig.at("resume:decide_timeout"))
        assertEquals(8_000L, rig.at("stop:late_stop_requested"))
        assertNull(rig.at("rearm"))
    }

    @Test fun anUnexpectedFailureWhileDecidingStillResumesTheAnswer() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; classifyThrows = true }
        rig.run()
        assertNotNull(rig.at("resume:decision_error"))
        assertNotNull(rig.at("end@"))
        assertNull(rig.at("rearm"))
    }

    @Test fun aLateReplaceStillCountsAfterTheAnswerHasEnded() {
        // His new request must never vanish because a short answer finished while the verdict was slow.
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 25_000; answer = replace; endedAt = 7_000 }
        rig.run()
        assertEquals(5_000L, rig.at("resume:decide_timeout"))
        assertEquals(25_000L, rig.at("replace"))
        assertNull(rig.at("rearm"))
    }

    @Test fun lateReplaceStillReplacesAndNeverRearms() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 8_000; answer = replace }
        rig.run()
        assertEquals(8_000L, rig.at("replace"))
        assertNull(rig.at("rearm"))
        assertTrue("the replacement keeps the audio", rig.wav.all { it == 1.toByte() })
    }

    @Test fun lateDecisionIsDroppedWhenAnotherTurnBegan() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 8_000; answer = stop; ownedUntil = 6_000 }
        rig.run()
        assertNull(rig.at("stop"))
        assertNull(rig.at("rearm"))
        assertTrue("stopped waiting once the turn was gone", rig.now < 8_000)
    }

    @Test fun secondInterruptionCannotStartBeforeTheFirstDecisionEnds() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 8_000 }
        rig.run()
        assertTrue(rig.calls.indexOfFirst { it.startsWith("end") } < rig.calls.indexOfFirst { it.startsWith("rearm") })
        assertEquals(1, rig.calls.count { it.startsWith("rearm") })
    }

    @Test fun closeDuringTheCapturePhaseDoesNothingToTheSink() {
        val rig = Rig().apply { voiceUntil = 20_000; ownedUntil = 3_000 }
        rig.run()
        assertNull(rig.at("resume"))
        assertNull(rig.at("stop"))
        assertEquals(3_000L, rig.at("release"))
        assertNull(rig.at("rearm"))
    }

    @Test fun cancelWhileTheClassifierRunsDoesNothingToTheSink() {
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 3_000; ownedUntil = 2_000 }
        rig.run()
        assertNull(rig.at("resume"))
        assertNull(rig.at("rearm"))
    }

    @Test fun volumeZeroDuringThePauseKeepsTheDeviceSilentAfterTheResume() {
        val played = booleanArrayOf(false)
        val device = object : HandsFreePcmDevice {
            override fun write(bytes: ByteArray, offset: Int, count: Int) = count
            override fun playedFrames() = 0L
            override fun endMarker(frame: Int, reached: () -> Unit) = Unit
            override fun play() { played[0] = true }
            override fun pause() { played[0] = false }
            override fun stop() = Unit
            override fun close() = Unit
        }
        val sink = HandsFreeStreamingPcmSink({ device })
        sink.write(ByteArray(40), 0, 40)
        assertTrue(sink.pausePlayback())
        sink.setVolumeHold(true)
        val rig = Rig().apply { voiceUntil = 500; completeAt = 1_000; answerAt = 1_200; this.sink = sink }
        rig.run()
        assertNotNull(rig.at("resume:classifier_resume"))
        assertFalse("the hold still owns the device", played[0])
        sink.setVolumeHold(false)
        assertTrue(played[0])
        sink.abort(); sink.close()
    }
}
