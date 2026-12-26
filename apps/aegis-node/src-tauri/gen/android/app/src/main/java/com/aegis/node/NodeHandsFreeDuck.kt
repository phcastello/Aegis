package com.aegis.node

/**
 * Lowers only her own audio while a sound is checked for a word; the device volume is never touched.
 * One gain with a linear ramp per sample, so chunk boundaries cannot change the result.
 */
internal class HandsFreeDuck {
    @Volatile private var target = 1.0
    private var gain = 1.0

    fun set(on: Boolean) { target = if (on) DUCK_GAIN else 1.0 }

    /** False when nothing needs changing (full gain and no ramp pending). */
    fun engaged() = target != 1.0 || gain != 1.0

    fun apply(pcm: ByteArray, offset: Int, count: Int) {
        val goal = target
        for (index in offset until offset + count step 2) {
            gain = if (gain < goal) minOf(goal, gain + STEP) else maxOf(goal, gain - STEP)
            val sample = ((pcm[index].toInt() and 255) or (pcm[index + 1].toInt() shl 8)).toShort().toInt()
            val scaled = (sample * gain).toInt()
            pcm[index] = scaled.toByte()
            pcm[index + 1] = (scaled shr 8).toByte()
        }
    }

    companion object {
        /** About -8 dB. */
        const val DUCK_GAIN = 0.398
        /** Full swing in about 100 ms at 24 kHz. */
        const val STEP = (1.0 - DUCK_GAIN) / 2400
    }
}
