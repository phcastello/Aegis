package com.aegis.node

import java.text.Normalizer

/** What the speech-to-text heard while she talks. The text is judged here and never kept. */
internal enum class HandsFreeHeard { WORD, NO_WORD, ECHO, ACKNOWLEDGEMENT }

/**
 * Only a real word may pause her. Pure: no audio, no clock, no storage.
 * shortcut: echo is exact folded-word match, not fuzzy recognition-error tolerance; upgrade if real echo leaks through.
 */
internal object HandsFreeInterruptionWords {
    /** Closed set of interjections that mean "I am listening", not "stop". */
    private val ACKNOWLEDGEMENTS = setOf("aham", "aha", "uhum", "hum", "hmm", "mm", "ahn", "uhn", "ah", "eh")
    private val DESCRIPTION = Regex("""\[[^\]]*\]|\([^)]*\)|\*[^*]*\*""")
    private val LETTERS = Regex("""\p{L}+""")
    private val MARKS = Regex("""\p{Mn}+""")

    /**
     * [independentOfPlayback] is the echo canceller's verdict: when it says the sound is his, a
     * repeated word still counts as a word.
     */
    fun classify(heard: String, playing: String, independentOfPlayback: Boolean): HandsFreeHeard {
        val words = tokens(heard.replace(DESCRIPTION, " "))
        if (words.isEmpty()) return HandsFreeHeard.NO_WORD
        if (words.all { it in ACKNOWLEDGEMENTS }) return HandsFreeHeard.ACKNOWLEDGEMENT
        if (!independentOfPlayback) {
            val spoken = tokens(playing).toSet()
            if (words.all { it in spoken }) return HandsFreeHeard.ECHO
        }
        return HandsFreeHeard.WORD
    }

    /** Letters only, lowercase, accents folded; one-letter fragments are noise. */
    private fun tokens(text: String): List<String> =
        LETTERS.findAll(fold(text.lowercase())).map { it.value }.filter { it.length > 1 }.toList()

    private fun fold(text: String) = Normalizer.normalize(text, Normalizer.Form.NFD).replace(MARKS, "")
}
