package com.aegis.node

import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

internal enum class HandsFreeCheckStart { CHECKING, PAUSE, IGNORE }

/** What the capture asks while a sound that looks like a voice is checked for a real word. */
internal interface HandsFreeWordCheck {
    /** CHECKING: keep talking and keep capturing. PAUSE: old behaviour. IGNORE: keep listening, change nothing. */
    fun begin(prefix: ShortArray, independent: Boolean, final: Boolean): HandsFreeCheckStart
    /** True while the last noise still spaces the next check out. */
    fun spaced(): Boolean
    /** Sustained voice of his: PAUSE unless the words heard so far say echo or an acknowledgement. */
    fun sustained(): HandsFreeWordGate.Step
    /** One frame of the sound with the echo canceller's verdict for it. */
    fun feed(frame: ShortArray, independent: Boolean)
    /** PAUSE (a word came), CLOSE (the check ended without one) or NONE. Never blocks. */
    fun poll(): HandsFreeWordGate.Step
    /** His sound ended while still checking: the unanswered tail gets a last commit; poll() then decides. */
    fun soundEnded()
    fun close()
}

/**
 * One gate, one check transcription (literal mode, several commits), the duck and the metrics.
 * Text is judged and dropped: never stored or logged. Times are the caller's clock so tests run with a fake one.
 * Commit schedule (word-interruption-spec, measured part): see [COMMIT_AT_MS]; docs/v0.10.0/hands-free-palavras.md.
 */
internal class HandsFreeRealtimeWordCheck(
    private val clock: () -> Long,
    /** [onText] gets the answer of every commit, empty or not, in order. */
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
    private val answers = AtomicInteger(0)
    private var source: HandsFreeWordSource? = null
    private var soundAt = 0L
    @Volatile private var firstTextAt = -1L
    private var frames = 0
    private var independentFrames = 0
    private var soundEndedAt = -1L
    private var ignoredReason = ""
    // Samples of his sound (pre-roll excluded) and of everything sent, including pre-roll and padding.
    private var soundSamples = 0L
    private var sentSamples = 0L
    private var committedSamples = 0L
    private var soundAtCommit = 0L
    private var commits = 0
    private var commitAt = 0L
    private var step = 0
    private var tail = false
    private val joined = StringBuilder()
    private var pieces = 0

    override fun spaced() = gate.spacedOut(clock())

    override fun sustained(): HandsFreeWordGate.Step {
        if (source == null) return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        // Her own voice leaking or a word of hers needs the first answer to be told apart: wait for it, at most SUSTAINED_WAIT_MS.
        if (answers.get() == 0 && clock() - soundAt < SUSTAINED_WAIT_MS) return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        // Words heard so far that are her own or an "aham" outweigh the sound: it may be her voice leaking.
        if (joined.isNotEmpty() && HandsFreeInterruptionWords.classify(joined.toString(), spoken(), independentFrames * 2 > frames) != HandsFreeHeard.WORD)
            return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        return finish(gate.sustained())
    }

    override fun begin(prefix: ShortArray, independent: Boolean, final: Boolean): HandsFreeCheckStart {
        val now = clock()
        val step = gate.onSound(now, playing = true, transcriptionAvailable = now >= unavailableUntil.get(), final = final)
        if (step.action == HandsFreeWordGate.Action.NONE) { record("spaced_out", -1, -1); return HandsFreeCheckStart.IGNORE }
        if (step.action == HandsFreeWordGate.Action.PAUSE) { record(step.reason, -1, 0); return HandsFreeCheckStart.PAUSE }
        soundAt = now; firstTextAt = -1; ignoredReason = ""; soundEndedAt = -1; frames = 1; independentFrames = if (independent) 1 else 0
        texts.clear(); answers.set(0); soundSamples = 0; sentSamples = prefix.size.toLong(); committedSamples = 0; soundAtCommit = 0
        commits = 0; this.step = 0; tail = false; joined.setLength(0); pieces = 0
        val opened = try { open { text -> if (firstTextAt < 0 && text.isNotBlank()) firstTextAt = clock(); texts.add(text); answers.incrementAndGet() } } catch (_: Exception) { null }
        if (opened == null) return fail(now)
        source = opened
        opened.append(prefix, prefix.size)
        duck(true)
        return HandsFreeCheckStart.CHECKING
    }

    override fun feed(frame: ShortArray, independent: Boolean) {
        source?.append(frame, frame.size)
        frames++; if (independent) independentFrames++
        soundSamples += frame.size; sentSamples += frame.size
    }

    override fun poll(): HandsFreeWordGate.Step {
        val live = source ?: return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        // Read before draining: every answer counted here was queued before, so none is judged late.
        val answered = answers.get()
        while (true) {
            val text = texts.poll() ?: break
            val step = judge(text)
            if (step.action != HandsFreeWordGate.Action.NONE) return finish(step)
        }
        val now = clock()
        val waiting = commits > answered
        // A stalled connection is as bad as a broken one: he must still be able to interrupt her.
        if (live.failed() || waiting && now - commitAt >= ANSWER_MS) return unavailable()
        // Late but not failed (a weak mobile network): keep the old pause for this sound only a short while, not for a minute.
        if (!live.ready() && now - soundAt >= READY_MS) return unavailable(SLOW_MS)
        if (soundEndedAt >= 0) {
            if (waiting) return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
            // A commit before the session is ready would fail it; the ready bound above ends the wait.
            if (tail) { if (live.ready()) { tail = false; sendCommit(live, now, pad = true) }; return HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE) }
            // The spacing counts from the end of his sound, not from the end of the wait.
            return finish(gate.end(soundEndedAt, countsForSpacing()))
        }
        if (!waiting && live.ready()) commitIfDue(live, now)
        return gate.tick(now, countsForSpacing()).let { if (it.action == HandsFreeWordGate.Action.NONE) it else finish(it) }
    }

    override fun soundEnded() {
        if (source == null || soundEndedAt >= 0) return
        soundEndedAt = clock()
        // A first commit needs 300 ms of audio; later ones only when a real tail of sound is still unanswered.
        tail = if (commits == 0) sentSamples >= MIN_AUDIO_SAMPLES else soundSamples - soundAtCommit >= TAIL_MIN_SAMPLES
    }

    private fun commitIfDue(live: HandsFreeWordSource, now: Long) {
        if (step >= COMMIT_AT_MS.size || soundSamples / 16 < COMMIT_AT_MS[step] || (sentSamples - committedSamples) / 16 < MIN_NEW_MS) return
        while (step < COMMIT_AT_MS.size && COMMIT_AT_MS[step] <= soundSamples / 16) step++
        sendCommit(live, now, pad = false)
    }

    private fun sendCommit(live: HandsFreeWordSource, now: Long, pad: Boolean) {
        // The silence that follows his short sound completes the audio the provider needs for a commit.
        val missing = (MIN_NEW_MS * 16 - (sentSamples - committedSamples)).toInt()
        if (pad && missing > 0) { live.append(ShortArray(missing), missing); sentSamples += missing }
        live.commit()
        commits++; commitAt = now; committedSamples = sentSamples; soundAtCommit = soundSamples
    }

    private fun countsForSpacing() = ignoredReason != "echo" && independentFrames * 2 > frames

    private fun unavailable(forMs: Long = UNAVAILABLE_MS) = finish(gate.fallback().also { unavailableUntil.set(clock() + forMs) })

    override fun close() { if (source != null) { duck(false); source?.close(); source = null }; joined.setLength(0) }

    /** Each answer alone and all of them joined, since one phrase may be split across commits. */
    private fun judge(text: String): HandsFreeWordGate.Step {
        val independent = independentFrames * 2 > frames
        var heard = HandsFreeInterruptionWords.classify(text, spoken(), independent)
        if (text.isNotBlank()) {
            pieces++
            if (joined.length + text.length < MAX_JOINED_CHARS) joined.append(' ').append(text)
            if (heard != HandsFreeHeard.WORD && pieces > 1 && HandsFreeInterruptionWords.classify(joined.toString(), spoken(), independent) == HandsFreeHeard.WORD)
                heard = HandsFreeHeard.WORD
        }
        if (heard != HandsFreeHeard.WORD) ignoredReason = heard.name.lowercase().takeIf { it != "no_word" } ?: ignoredReason
        return gate.onText(heard)
    }

    private fun finish(step: HandsFreeWordGate.Step): HandsFreeWordGate.Step {
        val now = clock()
        val reason = if (step.action == HandsFreeWordGate.Action.CLOSE && ignoredReason.isNotEmpty()) ignoredReason else step.reason
        record(reason, if (firstTextAt < 0) -1 else firstTextAt - soundAt, now - soundAt)
        close()
        return step.copy(reason = reason)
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
        const val SLOW_MS = 5_000L
        /** The server must accept the session this fast, or the old immediate pause takes over. */
        const val READY_MS = 1_200L
        const val SUSTAINED_WAIT_MS = 900L
        /** A commit gets this long for its answer (measured 0.17 to 0.19 s), else the old pause takes over. */
        const val ANSWER_MS = 1_200L
        /** Milliseconds of his sound (pre-roll excluded) at which a commit is sent while no word was found. */
        val COMMIT_AT_MS = longArrayOf(500, 900, 1_400, 2_000)
        /** The provider closes the session below 300 ms of new audio; 350 keeps a margin. */
        const val MIN_NEW_MS = 350L
        private const val MIN_AUDIO_SAMPLES = 300L * 16
        /** A sound tail shorter than this after the last commit is not worth another one. */
        private const val TAIL_MIN_SAMPLES = 150L * 16
        private const val MAX_JOINED_CHARS = 2_000
    }
}
