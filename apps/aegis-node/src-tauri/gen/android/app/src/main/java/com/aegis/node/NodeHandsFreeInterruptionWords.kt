package com.aegis.node

import java.text.Normalizer

/** What the speech-to-text heard while she talks. The text is judged here and never kept. */
internal enum class HandsFreeHeard { WORD, NO_WORD, ECHO, ACKNOWLEDGEMENT }

/**
 * Only a real word may pause her. Pure: no audio, no clock, no storage.
 * Echo tolerates one wrong letter in words of 4+ letters (recognition errors); shorter words must match exactly.
 * shortcut: a single repeated word under ambiguous echo evidence stays echo; upgrade if the measured "para" misses.
 */
internal object HandsFreeInterruptionWords {
    /** Closed set of interjections that mean "I am listening", not "stop". */
    private const val ECHO_RUN_WORDS = 3
    private val ACKNOWLEDGEMENTS = setOf("aham", "aha", "uhum", "hum", "hmm", "mm", "ahn", "uhn", "ah", "eh", "sim", "isso", "ta")
    /** Sound labels the transcription service writes without brackets (Portuguese, accents folded): vocabulary of the service, not words. */
    private val SOUND_LABELS = setOf("aplausos", "aplauso", "palmas", "risos", "riso", "risada", "risadas", "musica", "ruido", "silencio")
    /** "aaah", "eeeh": the same letter three or more times in a row. */
    private val STRETCHED = Regex("""(\p{L})\1{2,}""")
    private val DESCRIPTION = Regex("""\[[^\]]*\]|\([^)]*\)|\*[^*]*\*""")
    private val LETTERS = Regex("""\p{L}+""")
    private val MARKS = Regex("""\p{Mn}+""")

    /**
     * [independentOfPlayback] is the echo canceller's verdict: when it says the sound is his, a
     * repeated word still counts as a word.
     */
    fun classify(heard: String, playing: String, independentOfPlayback: Boolean): HandsFreeHeard {
        val words = tokens(heard.replace(DESCRIPTION, " "))
        if (words.isEmpty() || words.all { it in SOUND_LABELS }) return HandsFreeHeard.NO_WORD
        // Labels and interjections together (joined answers) are still no speech.
        if (words.all { it in ACKNOWLEDGEMENTS || it in SOUND_LABELS }) return HandsFreeHeard.ACKNOWLEDGEMENT
        val spoken = tokens(playing).toSet()
        // A run of her own words is echo whatever the canceller says; one or two repeated words stay his.
        if (words.all { w -> spoken.any { near(w, it) } } && (!independentOfPlayback || words.size >= ECHO_RUN_WORDS)) return HandsFreeHeard.ECHO
        return HandsFreeHeard.WORD
    }

    private fun near(a: String, b: String): Boolean {
        if (a == b) return true
        if (a.length < 4 || b.length < 4 || kotlin.math.abs(a.length - b.length) > 1) return false
        if (a.length == b.length) return a.indices.count { a[it] != b[it] } <= 1
        val (long, short) = if (a.length > b.length) a to b else b to a
        return long.indices.any { long.removeRange(it, it + 1) == short }
    }

    /** Letters only, lowercase, accents folded; one-letter fragments and stretched vocalisations are noise. */
    private fun tokens(text: String): List<String> =
        LETTERS.findAll(fold(text.lowercase())).map { it.value }.filter { it.length > 1 && !STRETCHED.containsMatchIn(it) }.toList()

    private fun fold(text: String) = Normalizer.normalize(text, Normalizer.Form.NFD).replace(MARKS, "")
}
