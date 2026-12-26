package com.aegis.node

/**
 * Decides when a sound while she talks may open a transcription and when a word may pause her.
 * Pure: the caller passes the time, so tests run with a fake clock.
 * The duck and the transcription belong to HandsFreeRealtimeWordCheck, which owns one gate.
 */
internal class HandsFreeWordGate {
    enum class Action { NONE, OPEN, PAUSE, CLOSE }

    data class Step(val action: Action, val reason: String = "")

    private var checkingSince: Long? = null
    private var quietUntil = 0L
    private var noiseAttempts = 0

    /** A sound the detector takes for voice. Nothing happens unless she is talking. */
    fun onSound(now: Long, playing: Boolean, transcriptionAvailable: Boolean): Step {
        if (!playing || checkingSince != null) return Step(Action.NONE)
        if (now < quietUntil) return Step(Action.NONE, "spaced_out")
        // Without partials the old behaviour is the only way he can still interrupt her.
        if (!transcriptionAvailable) return Step(Action.PAUSE, "transcription_unavailable")
        checkingSince = now
        return Step(Action.OPEN)
    }

    /** A partial or final text from the transcription. Only a real word pauses her. */
    fun onText(heard: HandsFreeHeard): Step {
        if (checkingSince == null || heard != HandsFreeHeard.WORD) return Step(Action.NONE, heard.name.lowercase())
        checkingSince = null
        noiseAttempts = 0
        return Step(Action.PAUSE, "word")
    }

    /** Ends a check that heard no word within [NO_WORD_MS] and spaces the next one out. */
    fun tick(now: Long): Step {
        val since = checkingSince ?: return Step(Action.NONE)
        return if (now - since < NO_WORD_MS) Step(Action.NONE) else end(now)
    }

    /** The transcription broke mid-check: he must still be able to interrupt, so pause as before. */
    fun fallback(): Step {
        if (checkingSince == null) return Step(Action.NONE)
        checkingSince = null
        return Step(Action.PAUSE, "transcription_unavailable")
    }

    /** Ends the check without a word (time ran out or his sound ended). */
    fun end(now: Long): Step {
        if (checkingSince == null) return Step(Action.NONE)
        checkingSince = null
        noiseAttempts++
        // shortcut: fixed doubling gap, no jitter; upgrade if a real dog barking still opens too many sessions.
        quietUntil = now + minOf(MAX_SPACING_MS, BASE_SPACING_MS shl minOf(noiseAttempts - 1, 4))
        return Step(Action.CLOSE, "no_word")
    }

    companion object {
        /** About 2.5 s of sound with no word ends the check. */
        const val NO_WORD_MS = 2_500L
        const val BASE_SPACING_MS = 250L
        /** Never deaf to a clear voice for more than about 1.5 s. */
        const val MAX_SPACING_MS = 1_500L
    }
}
