package com.aegis.node

import java.util.concurrent.CompletableFuture

internal interface PauseCapture {
    fun isComplete(): Boolean
    /** Clock time of the last frame with his voice, or null before any. */
    fun lastVoiceAt(): Long?
    fun take(): BargeInCommand?
    /** How long a capture may run before it is given up; a long speech lasts longer than the plain limit. */
    fun guardMs(): Long = HandsFreePauseDecision.CAPTURE_GUARD_MS
    /** Stops the microphone and reports whether it was really released. */
    fun release(): Boolean
}

/** Every method is a no-op unless the turn is still the one that was paused. */
internal interface PauseHost {
    fun owns(): Boolean
    fun resume(released: Boolean, reason: String): Boolean
    fun stop(reason: String)
    fun replace(command: BargeInCommand, prepared: PreparedVoiceInterruption)
    fun record(outcome: String, reason: String)
    fun end()
    fun rearm()
    /** True once the answer has been played to its end: nothing is left to stop or replace. */
    fun answerEnded(): Boolean = false
}

/**
 * Decides one interruption while her answer is paused. He is never talked over: the clock
 * for deciding starts when he stops speaking. A decision that arrives after she resumed
 * still counts while the turn is current.
 */
internal class HandsFreePauseDecision(
    private val clock: () -> Long,
    private val sleep: (Long) -> Unit,
    private val capture: PauseCapture,
    private val classify: (BargeInCommand) -> CompletableFuture<VoiceInterruptionDecision?>,
    private val host: PauseHost
) {
    private var canRearm = false
    private var replaced = false
    private var canResume = false
    private var settled = false

    fun run() {
        try { decide() } catch (error: Throwable) {
            // Whatever went wrong, she must not stay paused.
            if (!settled && host.owns()) resumeNow("decision_error", rearm = false)
        } finally { host.end() }
        if (canRearm && host.owns()) host.rearm()
    }

    private fun decide() {
        val start = clock()
        var noise = false
        while (!capture.isComplete()) {
            if (!host.owns()) { capture.release(); return }
            val now = clock()
            // Voice from before the pause (the word check) must not make the first pass look like noise.
            if (now - maxOf(capture.lastVoiceAt() ?: start, start) >= NOISE_MS) { noise = true; break }
            if (now - start >= capture.guardMs()) break
            sleep(POLL_MS)
        }
        val command = if (noise) null else capture.take()
        if (command == null) { resumeNow(if (noise) "noise_only" else "utterance_empty"); return }
        try {
            val stopped = clock()
            val pending = classify(command)
            while (!pending.isDone && clock() - stopped < DECIDE_MS) {
                if (!host.owns()) { capture.release(); return }
                sleep(POLL_MS)
            }
            if (!pending.isDone) {
                resumeNow("decide_timeout", rearm = false)
                val resumed = canResume
                while (!pending.isDone && clock() - stopped < LATE_WAIT_MS + audioMs(command)) {
                    if (!host.owns()) return
                    sleep(POLL_MS)
                }
                // Only a stop or replace ends the answer; anything else leaves her playing and listening again.
                canRearm = resumed && (if (pending.isDone) act(pending, command, late = true)
                    else true.also { host.record("resume", if (host.answerEnded()) "answer_ended" else "late_expired") })
            } else act(pending, command, late = false)
        } finally {
            // A replacement keeps the audio for its own turn.
            if (!replaced) command.wav.fill(0)
        }
    }

    /** STT and the wait for the original grow with the audio, so the late wait does too. */
    private fun audioMs(command: BargeInCommand) = (command.wav.size - 44).coerceAtLeast(0) / 32L

    private fun resumeNow(reason: String, rearm: Boolean = true) {
        settled = true
        val resumed = host.resume(capture.release(), reason)
        canResume = resumed
        canRearm = resumed && rearm
    }

    private fun act(pending: CompletableFuture<VoiceInterruptionDecision?>, command: BargeInCommand, late: Boolean): Boolean {
        val result = try { pending.get() } catch (_: Exception) {
            if (!late) resumeNow("decision_error")
            return true
        }
        val prefix = if (late) "late_" else ""
        return when {
            result == null -> { if (!late) resumeNow("not_current"); true }
            result.disposition == VoiceInterruptionDisposition.STOP -> {
                settled = true
                capture.release()
                host.stop(prefix + "stop_requested")
                false
            }
            result.disposition == VoiceInterruptionDisposition.REPLACE -> {
                settled = true
                capture.release()
                replaced = true
                host.replace(command, checkNotNull(result.replacement))
                false
            }
            else -> { if (!late) resumeNow("classifier_resume"); true }
        }
    }

    companion object {
        const val POLL_MS = 50L
        /** No voice for this long after the first sound: it was noise, she resumes. */
        const val NOISE_MS = 2_000L
        /** The present capture limit is 20 s; this only guards a capture that never reports. */
        const val CAPTURE_GUARD_MS = 22_000L
        /** From the moment he stops speaking. */
        const val DECIDE_MS = 4_000L
        /** STT and classify each stop at 12 s; a result after this is dropped. */
        const val LATE_WAIT_MS = 30_000L
    }
}
