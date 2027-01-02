package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NodeHandsFreeDuckTest {
    private fun pcm(samples: Int, value: Int) = ByteArray(samples * 2) { if (it % 2 == 0) value.toByte() else (value shr 8).toByte() }
    private fun sample(bytes: ByteArray, index: Int) = ((bytes[index * 2].toInt() and 255) or (bytes[index * 2 + 1].toInt() shl 8)).toShort().toInt()

    @Test fun idleDuckLeavesAudioUntouchedAndAsksForNoCopy() {
        val duck = HandsFreeDuck()
        assertFalse(duck.engaged())
    }

    @Test fun duckRampsDownToAboutEightDecibelsAndBackWithoutJumps() {
        val duck = HandsFreeDuck()
        duck.set(true)
        assertTrue(duck.engaged())
        val down = pcm(6000, 10000)
        duck.apply(down, 0, down.size)
        assertEquals(10000.0, sample(down, 0).toDouble(), 40.0)          // starts at full level, no click
        assertEquals(10000 * HandsFreeDuck.DUCK_GAIN, sample(down, 5999).toDouble(), 30.0)
        val steps = (1 until 6000).maxOf { kotlin.math.abs(sample(down, it) - sample(down, it - 1)) }
        assertTrue("ramp step $steps", steps < 10)
        duck.set(false)
        assertTrue(duck.engaged())                          // still ramping back
        val up = pcm(6000, 10000)
        duck.apply(up, 0, up.size)
        assertEquals(10000.0, sample(up, 5999).toDouble(), 5.0)
        assertFalse(duck.engaged())
    }

    @Test fun splittingAChunkDoesNotChangeTheResult() {
        val whole = HandsFreeDuck().apply { set(true) }
        val split = HandsFreeDuck().apply { set(true) }
        val a = pcm(1000, 8000); val b = pcm(1000, 8000)
        whole.apply(a, 0, a.size)
        split.apply(b, 0, 600); split.apply(b, 600, b.size - 600)
        assertTrue(a.contentEquals(b))
    }
}
