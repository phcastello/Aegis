package com.aegis.node

import java.text.Normalizer

/**
 * One continuous stretch of speech-like sound, counted frame by frame (20 ms). A frame counts only when the speech
 * classifier calls it voice, the echo canceller says it is not her, and the mechanical-noise gate does not call it a hum.
 * A short silence inside the stretch (between syllables) is allowed; a long one starts a new stretch.
 * Pure: no clock, so tests run on frames.
 */
internal class HandsFreeVoiceRun {
    private var frame = 0
    private var start = -1
    private var last = -1
    private var voiced = 0

    fun add(voice: Boolean) {
        val at = frame++
        if (!voice) return
        if (start < 0 || at - last - 1 > MAX_GAP_FRAMES) { start = at; voiced = 0 }
        last = at
        voiced++
    }

    fun reset() { frame = 0; start = -1; last = -1; voiced = 0 }

    /** Voice frames of the stretch that is still going on. */
    val runVoiced: Int get() = if (going()) voiced else 0
    val spanMs: Long get() = if (going()) (last - start + 1) * FRAME_MS else 0L

    /**
     * Long enough and dense enough to be a person talking: dog barks (about 0.4 s) and wind gusts stay below it,
     * and a stretch full of holes (barks every 0.5 s) is not dense.
     */
    fun sustained() = going() && spanMs >= SUSTAINED_MS && voiced * FRAME_MS * 2 >= spanMs

    private fun going() = start >= 0 && frame - 1 - last <= MAX_GAP_FRAMES

    companion object {
        const val FRAME_MS = 20L
        const val MAX_GAP_FRAMES = 10
        /**
         * Short question "Você iria?" lasts 0.8 s and its voiced stretch about 0.65 to 0.75 s; the longest sound the
         * phone has to ignore is a bark of 0.4 s (docs/v0.10.0/hands-free-palavras.md). 600 ms sits between them.
         */
        const val SUSTAINED_MS = 600L
    }
}

/**
 * He said the same thing twice because she had not stopped: an incomplete first piece followed by the whole repetition.
 * The earlier sentence is dropped when a later, longer one contains its words in a row. Words repeated inside one
 * sentence ("não, não, não") are never touched, and neither are identical sentences.
 */
internal object HandsFreeRepeatedPiece {
    private val SENTENCE_END = Regex("""(?<=[.!?…])\s+""")
    private val LETTERS = Regex("""[\p{L}\p{N}]+""")
    private val MARKS = Regex("""\p{Mn}+""")

    fun drop(text: String): String {
        val pieces = text.trim().split(SENTENCE_END).filter { it.isNotBlank() }
        if (pieces.size < 2) return text
        val words = pieces.map { piece -> LETTERS.findAll(Normalizer.normalize(piece.lowercase(), Normalizer.Form.NFD).replace(MARKS, "")).map { it.value }.toList() }
        val kept = pieces.indices.filter { i ->
            words[i].isEmpty() || (i + 1 until pieces.size).none { j -> words[j].size > words[i].size && contains(words[j], words[i]) }
        }
        return if (kept.size == pieces.size) text else kept.joinToString(" ") { pieces[it] }
    }

    private fun contains(long: List<String>, short: List<String>) =
        (0..long.size - short.size).any { at -> short.indices.all { long[at + it] == short[it] } }
}
