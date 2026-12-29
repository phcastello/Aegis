package com.aegis.node

/** What a capture without a live transcription stream needs: judge its audio so far (silently, off its thread), and tell the panel. */
internal interface HandsFreeLongSpeechHost {
    fun judge(wav: ByteArray): HandsFreeLongSpeech.Check
    fun warn()
}

/**
 * A command is not cut at 20 s any more: near 15 s the text so far is judged in silence ("is this for her?").
 * For her, the capture goes on one more check interval and is judged again, as long as every check brings new words
 * (up to two minutes); not for her, it is discarded at once. A check with no new words after the previous one means
 * noise holds the capture, not speech: it ends there and what was said is sent.
 * Everything here counts samples, never wall time, so a fake clock is just a number. The text of the check never
 * enters this class: only the verdict and how many words it had do.
 */
internal class HandsFreeLongSpeech(
    /** Sends a checkpoint to the transcription and asks for the text so far. False if it could not be sent. */
    private val ask: () -> Boolean
) {
    enum class Verdict { FOR_HER, NOT_FOR_HER, UNKNOWN, NO_WORDS }
    enum class Step { GO_ON, END, DISCARD }
    /** What a check returns: the verdict and the number of words of its text (never the text). */
    class Check(val verdict: Verdict, val words: Int)

    private var asks = 0
    private var answers = 0
    private var askedAt = 0
    private var nextAt = 0
    private var heard = 0
    var forHer = false; private set
    var discarded = false; private set
    /** Samples after which the command ends by length. It starts as today (20 s). */
    var limit = BASE_SAMPLES; private set

    /** Called for each block of audio. [supported] is false when the server cannot take a long speech: then nothing changes (20 s). */
    @Synchronized fun step(length: Int, quiet: Int, supported: Boolean): Step {
        if (discarded) return Step.DISCARD
        if (limit == 0) return Step.END
        if (supported) {
            val at = when {
                // One pending check at a time; a positive check is followed by another one interval later.
                forHer -> if (answers >= asks && asks < MAX_CHECKS) nextAt else null
                asks == 0 -> CHECK_AT
                asks == 1 -> if (answers >= 1) SECOND_CHECK_AT else null
                else -> null
            }
            // The cut goes at a short dip between words; without one, a little after the time.
            if (at != null && length >= at && (quiet >= DIP_SAMPLES || length >= at + FORCE_AFTER_SAMPLES)) {
                val sent = ask()
                askedAt = length
                asks++; if (!sent) answers++
                limit = minOf(ABSOLUTE_SAMPLES, maxOf(limit, UNKNOWN_LIMIT_SAMPLES, if (forHer) length + HOLD_SAMPLES else 0))
            }
        }
        return if (length >= limit) Step.END else Step.GO_ON
    }

    /**
     * The verdict of the next check, in the order asked, and how many words its text had. A late one after the decision changes nothing.
     * A check with no new word since the previous one (or none at all) ends the capture where it is and what was said is sent.
     */
    fun verdict(check: Check) = verdict(check.verdict, check.words)
    @Synchronized fun verdict(value: Verdict, words: Int) {
        answers++
        if (discarded) return
        if (value == Verdict.NOT_FOR_HER && !forHer) { discarded = true; return }
        val fresh = words > heard
        heard = maxOf(heard, words)
        if (!fresh) { limit = 0; return }
        if (value == Verdict.FOR_HER || forHer) {
            forHer = true; nextAt = askedAt + CHECK_EVERY_SAMPLES
            limit = minOf(ABSOLUTE_SAMPLES, maxOf(limit, nextAt + FORCE_AFTER_SAMPLES + 1))
        // The second "no verdict" ends the command where it is, as today.
        } else if (value == Verdict.UNKNOWN && answers >= 2) limit = 0
    }

    /** The discreet line of the last 15 s before the absolute limit. */
    @Synchronized fun warning(length: Int): Boolean = forHer && length >= ABSOLUTE_SAMPLES - WARN_SAMPLES

    companion object {
        const val BASE_SAMPLES = 320000
        const val CHECK_AT = 240000
        const val SECOND_CHECK_AT = 416000
        const val UNKNOWN_LIMIT_SAMPLES = 480000
        const val CHECK_EVERY_SAMPLES = 320000
        const val HOLD_SAMPLES = 240000
        const val MAX_CHECKS = 6
        const val ABSOLUTE_SAMPLES = 1920000
        const val WARN_SAMPLES = 240000
        const val DIP_SAMPLES = 3200
        const val FORCE_AFTER_SAMPLES = 32000
        const val WARNING = "Está acabando o tempo desta fala"

        fun wordsOf(text: String): Int = text.split(Regex("\\s+")).count { it.isNotBlank() }

        fun verdictOf(name: String): Verdict = when (name) {
            "directed" -> Verdict.FOR_HER
            "not_directed" -> Verdict.NOT_FOR_HER
            else -> Verdict.UNKNOWN
        }
    }
}
