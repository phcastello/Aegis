package com.aegis.node

/** What a capture without a live transcription stream needs: the text of a piece of its audio, the silent judge of it, and the panel notice. */
internal interface HandsFreeLongSpeechHost {
    /** Transcribes [wav] apart from the turn; null when it cannot (that is not "no words"). The caller never keeps it beyond the check. */
    fun transcribe(wav: ByteArray): String?
    /** Judges [tail] (said after [before], the text already accepted as his; blank for the first check). */
    fun judge(tail: String, before: String): HandsFreeLongSpeech.Check
    fun warn()
}

/**
 * A command is not cut at 20 s any more: near 15 s the text so far is judged in silence ("is this for her?").
 * For her, the capture goes on one more check interval and is judged again, as long as every check brings new words
 * (up to two minutes); not for her, it is discarded at once. A check with no new words after the previous one means
 * noise holds the capture, not speech: it ends there and what was said is sent.
 * Before the first check, two early looks (about 5 s and 10 s) only count words, without judging or committing anything:
 * no new word between them means noise holds the capture, and it ends there. A look without data (null) never ends anything.
 * From the first positive check on, only what was said after the last accepted text is judged, with the accepted text as
 * context. If that part is clearly not for her, the capture ends and only the accepted text is sent ([cutAt]).
 * Everything here counts samples, never wall time, so a fake clock is just a number. Only the accepted text stays here, in
 * memory, until the capture ends; the text of a check never does.
 */
internal class HandsFreeLongSpeech(
    /** Sends a check of the speech said since sample [from] (what was accepted before it is context). False if it could not be sent. */
    private val ask: (from: Int) -> Boolean,
    /** Counts the words said since sample [from], without judging or committing; the answer comes through [words]. False if it cannot. */
    private val askWords: ((from: Int) -> Boolean)? = null
) {
    enum class Verdict { FOR_HER, NOT_FOR_HER, UNKNOWN, NO_WORDS }
    enum class Step { GO_ON, END, DISCARD }
    /** What a check returns: the verdict and the number of words of its text (never the text). */
    class Check(val verdict: Verdict, val words: Int, val withContext: Boolean = false)

    private var asks = 0
    private var answers = 0
    private var askedAt = 0
    private var nextAt = 0
    private var heard = 0
    private var looksAsked = 0
    private var looksAnswered = 0
    private var looksKnown = 0
    private var lookedAt = 0
    /** Samples up to which his speech was accepted; later speech is judged apart. */
    var acceptedAt = 0; private set
    @Volatile var acceptedText = ""; private set
    /** Set when what came after the accepted speech is clearly not for her: the capture is sent cut here. */
    var cutAt: Int? = null; private set
    var forHer = false; private set
    var discarded = false; private set
    /** Samples after which the command ends by length. It starts as today (20 s). */
    var limit = BASE_SAMPLES; private set

    /** Called for each block of audio. [supported] is false when the server cannot take a long speech: then nothing changes (20 s). */
    @Synchronized fun step(length: Int, quiet: Int, supported: Boolean): Step {
        if (discarded) return Step.DISCARD
        if (limit == 0) return Step.END
        if (supported) {
            // One pending look at a time: an answer always belongs to the look that was asked last.
            if (askWords != null && asks == 0 && looksAsked < LOOKS && looksAnswered >= looksAsked && length < CHECK_AT) {
                val at = if (looksAsked == 0) LOOK_AT else maxOf(2 * LOOK_AT, lookedAt + LOOK_AT)
                if (length >= at && askWords.invoke(lookedAt)) { lookedAt = length; looksAsked++ }
            }
            val at = when {
                // One pending check at a time; a positive check is followed by another one interval later.
                forHer -> if (answers >= asks && asks < MAX_CHECKS) nextAt else null
                asks == 0 -> CHECK_AT
                asks == 1 -> if (answers >= 1) SECOND_CHECK_AT else null
                else -> null
            }
            // The cut goes at a short dip between words; without one, a little after the time.
            if (at != null && length >= at && (quiet >= DIP_SAMPLES || length >= at + FORCE_AFTER_SAMPLES)) {
                // All set before it is sent: an answer that comes back at once finds where it was asked and cannot be overwritten.
                askedAt = length; asks++
                limit = minOf(ABSOLUTE_SAMPLES, maxOf(limit, UNKNOWN_LIMIT_SAMPLES, if (forHer) length + HOLD_SAMPLES else 0))
                if (!ask(acceptedAt)) answers++
            }
        }
        return if (length >= limit) Step.END else Step.GO_ON
    }

    /**
     * The verdict of the next check, in the order asked, and how many words its text had. A late one after the decision changes nothing.
     * A check with no new word since the previous one (or none at all) ends the capture where it is and what was said is sent.
     */
    fun verdict(check: Check) = verdict(check.verdict, check.words, check.withContext)
    /** True when the judged text is now accepted as his. */
    @Synchronized fun verdict(value: Verdict, words: Int, withContext: Boolean = false): Boolean {
        answers++
        if (discarded) return false
        if (value == Verdict.NOT_FOR_HER && !forHer) { discarded = true; return false }
        val fresh = words > heard
        heard = maxOf(heard, words)
        if (!fresh) { limit = 0; return false }
        // After a positive check, "not for her" needs the judge to have seen what he had said (an older server ignores it and the capture goes on).
        if (value == Verdict.NOT_FOR_HER && forHer && withContext) { limit = 0; cutAt = acceptedAt; return false }
        if (value == Verdict.FOR_HER || forHer) {
            forHer = true; goOn()
            if (value == Verdict.FOR_HER) { acceptedAt = askedAt; heard = 0; return true }
        // The second "no verdict" ends the command where it is, as today.
        } else if (value == Verdict.UNKNOWN && answers >= 2) limit = 0
        return false
    }
    private fun goOn() {
        nextAt = askedAt + CHECK_EVERY_SAMPLES
        limit = minOf(ABSOLUTE_SAMPLES, maxOf(limit, nextAt + FORCE_AFTER_SAMPLES + 1))
    }
    /** The transcription of a check failed: nothing is known about what he said, so nothing ends and the next check covers it too. */
    @Synchronized fun unheard() { answers++; if (forHer) goOn() }

    /**
     * One check, the same on every path: [full] is everything said so far. The part after the accepted text is judged with the
     * accepted text as context, and [full] becomes the accepted text when the verdict allows it. A text that does not continue the
     * accepted one is judged whole.
     */
    fun judged(full: String, judge: (tail: String, before: String) -> Check) {
        val before = acceptedText
        val continues = before.isNotEmpty() && full.startsWith(before)
        if (verdict(judge(if (continues) full.substring(before.length).trim() else full, if (continues) before else ""))) acceptedText = full
    }
    /** [window] (said after the accepted text, from a capture that transcribes pieces) joined to the accepted text. */
    fun joined(window: String) = (acceptedText + " " + window).trim()

    /** The count of words said since the previous look, null when nothing is known. Two known looks, the second with none, end the capture before the first check. */
    @Synchronized fun words(fresh: Int?) {
        looksAnswered++
        if (fresh != null && ++looksKnown >= LOOKS && fresh == 0 && asks == 0 && !discarded && limit != 0) limit = 0
    }

    /** The discreet line of the last 15 s before the absolute limit. */
    @Synchronized fun warning(length: Int): Boolean = forHer && length >= ABSOLUTE_SAMPLES - WARN_SAMPLES

    companion object {
        /**
         * The long speech of a capture with no stream (speech over her voice): each look or check takes a snapshot of the audio since
         * the sample it is given, transcribes only that piece apart from the thread that keeps listening, and feeds the answer back.
         * A look pays for the new piece only, never for the whole audio again.
         */
        fun overPieces(host: HandsFreeLongSpeechHost, piece: (from: Int) -> ByteArray,
                       run: (() -> Unit) -> Unit = { Thread(it, "AegisLongSpeechCheck").apply { isDaemon = true; start() } }): HandsFreeLongSpeech {
            lateinit var speech: HandsFreeLongSpeech
            fun handle(from: Int, use: (String?) -> Unit): Boolean {
                val wav = piece(from)
                run { try { use(host.transcribe(wav)) } finally { wav.fill(0) } }
                return true
            }
            speech = HandsFreeLongSpeech(
                // A failed transcription is not a piece with no words: it must not end his speech.
                { from -> handle(from) { if (it == null) speech.unheard() else speech.judged(speech.joined(it), host::judge) } },
                { from -> handle(from) { speech.words(it?.let(::wordsOf)) } })
            return speech
        }
        const val BASE_SAMPLES = 320000
        const val LOOKS = 2
        const val LOOK_AT = 80000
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
