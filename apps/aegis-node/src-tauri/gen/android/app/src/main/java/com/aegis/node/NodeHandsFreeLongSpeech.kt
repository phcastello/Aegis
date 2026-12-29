package com.aegis.node

/** What a capture without a live transcription stream needs: judge its audio so far (silently, off its thread), and tell the panel. */
internal interface HandsFreeLongSpeechHost {
    fun judge(wav: ByteArray): HandsFreeLongSpeech.Verdict
    fun warn()
}

/**
 * A command is not cut at 20 s any more: near 15 s the text so far is judged in silence ("is this for her?").
 * For her, the capture goes on up to two minutes and ends at his normal pause; not for her, it is discarded at once.
 * Everything here counts samples, never wall time, so a fake clock is just a number. The text of the check never
 * enters this class: only the verdict does.
 */
internal class HandsFreeLongSpeech(
    /** Sends a checkpoint to the transcription. judge=true asks for the direction check; false only commits a segment. False if it could not be sent. */
    private val ask: (judge: Boolean) -> Boolean,
    /** Plain commits keep every provider segment short on a long speech; a capture without a live stream has none. */
    private val plainCommits: Boolean = true
) {
    enum class Verdict { FOR_HER, NOT_FOR_HER, UNKNOWN, NO_WORDS }
    enum class Step { GO_ON, END, DISCARD }

    private var asks = 0
    private var answers = 0
    private var plain = 0
    private var lastCommit = 0
    var forHer = false; private set
    var discarded = false; private set
    /** Samples after which the command ends by length. It starts as today (20 s). */
    var limit = BASE_SAMPLES; private set

    /** Called for each block of audio. [supported] is false when the server cannot take a long speech: then nothing changes (20 s). */
    @Synchronized fun step(length: Int, quiet: Int, supported: Boolean): Step {
        if (discarded) return Step.DISCARD
        if (supported) {
            val at = when {
                forHer -> if (plainCommits && plain < MAX_PLAIN) lastCommit + SEGMENT_SAMPLES else null
                asks == 0 -> CHECK_AT
                asks == 1 -> if (answers >= 1) SECOND_CHECK_AT else null // one pending check at a time
                else -> null
            }
            // The cut goes at a short dip between words; without one, a little after the time.
            if (at != null && length >= at && (quiet >= DIP_SAMPLES || length >= at + FORCE_AFTER_SAMPLES)) {
                val judge = !forHer
                val sent = ask(judge)
                lastCommit = length
                if (judge) { asks++; if (!sent) answers++; limit = maxOf(limit, UNKNOWN_LIMIT_SAMPLES) } else plain++
            }
        }
        return if (length >= limit) Step.END else Step.GO_ON
    }

    private var words = 0
    private var wordsAt = -1

    /** The text so far changed (a live partial) at [length] samples: remembers when it last gained a word. */
    @Synchronized fun heard(text: String, length: Int) {
        val count = text.split(' ').count { it.isNotBlank() }
        if (count > words) wordsAt = length
        words = count
    }

    /**
     * The verdict of the next check, in the order asked. A late one after the decision changes nothing.
     * A check that found no words, or (when partials were followed) no new word for [STALL_SAMPLES] before [length],
     * means noise holds the capture, not speech: it ends where it is and what was said is sent.
     */
    @Synchronized fun verdict(value: Verdict, length: Int = 0) {
        answers++
        if (discarded || forHer) return
        if (value == Verdict.NO_WORDS || value != Verdict.NOT_FOR_HER && wordsAt >= 0 && length - wordsAt >= STALL_SAMPLES) {
            limit = 0; return
        }
        when (value) {
            Verdict.FOR_HER -> { forHer = true; limit = ABSOLUTE_SAMPLES }
            Verdict.NOT_FOR_HER -> discarded = true
            // The second "no verdict" ends the command where it is, as today.
            Verdict.UNKNOWN -> if (answers >= 2) limit = 0
            Verdict.NO_WORDS -> Unit
        }
    }

    /** The discreet line of the last 15 s before the absolute limit. */
    @Synchronized fun warning(length: Int): Boolean = forHer && length >= ABSOLUTE_SAMPLES - WARN_SAMPLES

    companion object {
        const val BASE_SAMPLES = 320000
        const val CHECK_AT = 240000
        const val SECOND_CHECK_AT = 416000
        const val UNKNOWN_LIMIT_SAMPLES = 480000
        const val SEGMENT_SAMPLES = 480000
        const val ABSOLUTE_SAMPLES = 1920000
        const val WARN_SAMPLES = 240000
        const val DIP_SAMPLES = 3200
        const val FORCE_AFTER_SAMPLES = 32000
        const val MAX_PLAIN = 3
        const val STALL_SAMPLES = 64000
        const val WARNING = "Está acabando o tempo desta fala"

        fun verdictOf(name: String): Verdict = when (name) {
            "directed" -> Verdict.FOR_HER
            "not_directed" -> Verdict.NOT_FOR_HER
            else -> Verdict.UNKNOWN
        }
    }
}
