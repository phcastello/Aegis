package com.aegis.node

import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.atomic.AtomicLong

internal enum class HandsFreeCheckStart { CHECKING, PAUSE, IGNORE }

/** What the capture asks while a sound that looks like a voice is checked for a real word. */
internal interface HandsFreeWordCheck {
    /** CHECKING: keep talking and keep capturing. PAUSE: old behaviour. IGNORE: keep listening, change nothing. */
    fun begin(prefix: ShortArray, independent: Boolean): HandsFreeCheckStart
    /** One frame of the sound with the echo canceller's verdict for it. */
    fun feed(frame: ShortArray, independent: Boolean)
    /** PAUSE (a word came), CLOSE (the check ended without one) or NONE. Never blocks. */
    fun poll(): HandsFreeWordGate.Step
    /** His sound ended while still checking: ask the transcription for its last word; poll() then decides. */
    fun soundEnded()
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
    private val gate: HandsFreeWordGate = HandsFreeWordGate(),
    /** Shared by every check of the owner, so a pause does not forget that transcription is down. */
    private val unavailableUntil: AtomicLong = AtomicLong(0)
) : HandsFreeWordCheck {
    private val texts = ConcurrentLinkedQueue<String>()
    private var source: HandsFreeWordSource? = null
    private var soundAt = 0L
    @Volatile private var firstTextAt = -1L
    private var frames = 0
    private var independentFrames = 0
    private var soundEndedAt = -1L
    private var ignoredReason = ""

    override fun begin(prefix: ShortArray, independent: Boolean): HandsFreeCheckStart {
        val now = clock()
        val step = gate.onSound(now, playing = true, transcriptionAvailable = now >= unavailableUntil.get())
        if (step.action == HandsFreeWordGate.Action.NONE) { record("spaced_out", -1, -1); return HandsFreeCheckStart.IGNORE }
        if (step.action == HandsFreeWordGate.Action.PAUSE) { record(step.reason, -1, 0); return HandsFreeCheckStart.PAUSE }
        soundAt = now; firstTextAt = -1; ignoredReason = ""; soundEndedAt = -1; frames = 1; independentFrames = if (independent) 1 else 0; texts.clear()
        val opened = try { open { text -> if (firstTextAt < 0) firstTextAt = clock(); texts.add(text) } } catch (_: Exception) { null }
        if (opened == null) return fail(now)
        source = opened
        opened.append(prefix, prefix.size)
        duck(true)
        return HandsFreeCheckStart.CHECKING
    }

    override fun feed(frame: ShortArray, independent: Boolean) {
        source?.append(frame, frame.size)
        frames++; if (independent) independentFrames++
    }

    override fun poll(): HandsFreeWordGate.Step {
        val live = source ?: return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        while (true) {
            val text = texts.poll() ?: break
            val step = judge(text)
            if (step.action != HandsFreeWordGate.Action.NONE) return finish(step)
        }
        val now = clock()
        // A stalled connection is as bad as a broken one: he must still be able to interrupt her.
        if (live.failed() || !live.ready() && now - soundAt >= READY_MS) return unavailable()
        if (soundEndedAt >= 0) {
            val final = live.finalText()
                ?: return if (now - soundEndedAt >= FINAL_MS) unavailable() else HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
            if (firstTextAt < 0 && final.isNotBlank()) firstTextAt = now
            val step = judge(final)
            // The spacing counts from the end of his sound, not from the end of the wait.
            return finish(if (step.action != HandsFreeWordGate.Action.NONE) step else gate.end(soundEndedAt))
        }
        return gate.tick(now).let { if (it.action == HandsFreeWordGate.Action.NONE) it else finish(it) }
    }

    override fun soundEnded() {
        val live = source ?: return
        if (soundEndedAt >= 0) return
        soundEndedAt = clock()
        live.commit()
    }

    private fun unavailable() = finish(gate.fallback().also { unavailableUntil.set(clock() + UNAVAILABLE_MS) })

    override fun close() { if (source != null) { duck(false); source?.close(); source = null } }

    private fun judge(text: String): HandsFreeWordGate.Step {
        val heard = HandsFreeInterruptionWords.classify(text, spoken(), independentFrames * 2 > frames)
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
        unavailableUntil.set(now + UNAVAILABLE_MS)
        gate.fallback()
        record("transcription_unavailable", -1, 0)
        return HandsFreeCheckStart.PAUSE
    }

    companion object {
        /** After a failed connection (old server, offline) the present behaviour holds this long before retrying. */
        const val UNAVAILABLE_MS = 60_000L
        /** The server must accept the session this fast, or the old immediate pause takes over. */
        const val READY_MS = 900L
        /** After his sound ends the transcription gets this long for its last word. */
        const val FINAL_MS = 1_200L
    }
}
