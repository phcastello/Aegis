package com.aegis.node

import java.util.concurrent.ConcurrentLinkedQueue

internal enum class HandsFreeCheckStart { CHECKING, PAUSE, IGNORE }

/** What the capture asks while a sound that looks like a voice is checked for a real word. */
internal interface HandsFreeWordCheck {
    /** CHECKING: keep talking and keep capturing. PAUSE: old behaviour. IGNORE: keep listening, change nothing. */
    fun begin(prefix: ShortArray, independent: Boolean): HandsFreeCheckStart
    fun feed(frame: ShortArray)
    /** PAUSE (a word came), CLOSE (the check ended without one) or NONE. */
    fun poll(): HandsFreeWordGate.Step
    /** His sound ended while still checking: ask the transcription for its last word and decide now. */
    fun settle(): HandsFreeWordGate.Step
    fun close()
}

/**
 * One gate, one transcription per check, the duck and the metrics. Text is judged and dropped: never stored or logged.
 * Times are the caller's clock so tests run with a fake one.
 */
internal class HandsFreeRealtimeWordCheck(
    private val clock: () -> Long,
    private val open: (onText: (String) -> Unit) -> HandsFreeWordSource?,
    /** The words she is saying now and next to it, for the echo rule. */
    private val spoken: () -> String,
    private val duck: (Boolean) -> Unit,
    private val record: (reason: String, firstTextMs: Long, decisionMs: Long) -> Unit,
    private val gate: HandsFreeWordGate = HandsFreeWordGate()
) : HandsFreeWordCheck {
    private val texts = ConcurrentLinkedQueue<String>()
    private var source: HandsFreeWordSource? = null
    private var soundAt = 0L
    @Volatile private var firstTextAt = -1L
    private var independent = false
    private var ignoredReason = ""
    private var unavailableUntil = 0L

    override fun begin(prefix: ShortArray, independent: Boolean): HandsFreeCheckStart {
        val now = clock()
        val step = gate.onSound(now, playing = true, transcriptionAvailable = now >= unavailableUntil)
        if (step.action == HandsFreeWordGate.Action.NONE) { record("spaced_out", -1, -1); return HandsFreeCheckStart.IGNORE }
        if (step.action == HandsFreeWordGate.Action.PAUSE) { record(step.reason, -1, 0); return HandsFreeCheckStart.PAUSE }
        soundAt = now; firstTextAt = -1; ignoredReason = ""; this.independent = independent; texts.clear()
        val opened = try { open { text -> if (firstTextAt < 0) firstTextAt = clock(); texts.add(text) } } catch (_: Exception) { null }
        if (opened == null) return fail(now)
        source = opened
        opened.append(prefix, prefix.size)
        duck(true)
        return HandsFreeCheckStart.CHECKING
    }

    override fun feed(frame: ShortArray) { source?.append(frame, frame.size) }

    override fun poll(): HandsFreeWordGate.Step {
        val live = source ?: return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        while (true) {
            val text = texts.poll() ?: break
            val step = judge(text)
            if (step.action != HandsFreeWordGate.Action.NONE) return finish(step)
        }
        if (live.failed()) return finish(gate.fallback().also { unavailableUntil = clock() + UNAVAILABLE_MS })
        return gate.tick(clock()).let { if (it.action == HandsFreeWordGate.Action.NONE) it else finish(it) }
    }

    override fun settle(): HandsFreeWordGate.Step {
        val live = source ?: return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        live.commit()
        val final = live.awaitFinal()
        if (final == null) return finish(gate.fallback().also { unavailableUntil = clock() + UNAVAILABLE_MS })
        if (firstTextAt < 0 && final.isNotBlank()) firstTextAt = clock()
        texts.add(final)
        while (true) {
            val step = judge(texts.poll() ?: break)
            if (step.action != HandsFreeWordGate.Action.NONE) return finish(step)
        }
        return finish(gate.end(clock()))
    }

    override fun close() { if (source != null) { duck(false); source?.close(); source = null } }

    private fun judge(text: String): HandsFreeWordGate.Step {
        val heard = HandsFreeInterruptionWords.classify(text, spoken(), independent)
        if (heard != HandsFreeHeard.WORD) ignoredReason = heard.name.lowercase().takeIf { it != "no_word" } ?: ignoredReason
        return gate.onText(heard)
    }

    private fun finish(step: HandsFreeWordGate.Step): HandsFreeWordGate.Step {
        val now = clock()
        val reason = if (step.action == HandsFreeWordGate.Action.CLOSE && ignoredReason.isNotEmpty()) ignoredReason else step.reason
        record(reason, if (firstTextAt < 0) -1 else firstTextAt - soundAt, now - soundAt)
        close()
        return step
    }

    private fun fail(now: Long): HandsFreeCheckStart {
        unavailableUntil = now + UNAVAILABLE_MS
        gate.fallback()
        record("transcription_unavailable", -1, 0)
        return HandsFreeCheckStart.PAUSE
    }

    companion object {
        /** After a failed connection (old server, offline) the present behaviour holds this long before retrying. */
        const val UNAVAILABLE_MS = 60_000L
    }
}
