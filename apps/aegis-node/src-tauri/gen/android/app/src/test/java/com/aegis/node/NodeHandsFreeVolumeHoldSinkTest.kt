package com.aegis.node

import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayOutputStream

/** Volume hold is a second pause reason: the device plays only when neither reason is set. */
class NodeHandsFreeVolumeHoldSinkTest {
    private class Device : HandsFreePcmDevice {
        val recorded = ByteArrayOutputStream()
        val calls = mutableListOf<String>()
        var playing = false
        private var played = 0L
        override fun write(bytes: ByteArray, offset: Int, count: Int): Int {
            recorded.write(bytes, offset, count)
            if (playing) played += count / 2
            return count
        }
        override fun playedFrames() = played
        override fun endMarker(frame: Int, reached: () -> Unit) = Unit
        override fun play() { playing = true; calls.add("play") }
        override fun pause() { playing = false; calls.add("pause") }
        override fun stop() = Unit
        override fun close() = Unit
    }

    @Test fun interruptionResumeWhileHeldStaysPausedUntilHoldClears() {
        val device = Device()
        val sink = HandsFreeStreamingPcmSink({ device })
        sink.write(ByteArray(40), 0, 40)
        assertTrue(device.playing)
        assertTrue(sink.pausePlayback())
        sink.setVolumeHold(true)
        assertTrue(sink.resumePlayback())
        assertFalse("interruption resume must not play while the volume hold is set", device.playing)
        sink.setVolumeHold(false)
        assertTrue(device.playing)
        assertEquals(listOf("play", "pause", "pause", "play"), device.calls)
        sink.abort(); sink.close()
    }

    @Test fun holdAloneSilencesAndReleasePlaysWithoutInterruption() {
        val device = Device()
        val sink = HandsFreeStreamingPcmSink({ device })
        sink.write(ByteArray(40), 0, 40)
        sink.setVolumeHold(true)
        assertFalse(device.playing)
        sink.setVolumeHold(false)
        assertTrue(device.playing)
        sink.abort(); sink.close()
    }

    @Test fun holdBeforeFirstSoundCreatesDevicePausedAndWriterWaits() {
        val device = Device()
        lateinit var sink: HandsFreeStreamingPcmSink
        sink = HandsFreeStreamingPcmSink({ device }, beforeFirstSound = { sink.setVolumeHold(true) })
        val data = ByteArray(64) { (it % 100).toByte() }
        val writer = java.util.concurrent.Executors.newSingleThreadExecutor()
        try {
            val done = writer.submit { sink.write(data, 0, data.size) }
            Thread.sleep(300)
            assertFalse("no sound may be written while held", done.isDone)
            assertFalse(device.playing)
            assertTrue(device.recorded.size() == 0)
            sink.setVolumeHold(false)
            done.get(3, java.util.concurrent.TimeUnit.SECONDS)
            assertArrayEquals(data, device.recorded.toByteArray())
            assertTrue(device.playing)
        } finally {
            sink.abort(); sink.close(); writer.shutdownNow()
        }
    }

    @Test fun duckLowersOnlyWhatReachesTheDeviceAndLeavesTheCallersBytesAlone() {
        val device = Device()
        val sink = HandsFreeStreamingPcmSink({ device })
        val loud = ByteArray(8000) { if (it % 2 == 0) 0x10 else 0x27 } // 10000 per sample
        sink.write(loud, 0, loud.size)
        sink.setDuck(true)
        sink.write(loud, 0, loud.size)
        assertTrue(loud.all { it == 0x10.toByte() || it == 0x27.toByte() })
        val out = device.recorded.toByteArray()
        fun at(i: Int) = (out[i * 2].toInt() and 255) or (out[i * 2 + 1].toInt() shl 8)
        assertEquals(10000, at(0))
        assertEquals(10000, at(3999))                      // the first write was before the duck
        assertTrue("ducked to " + at(7999), at(7999) in 3900..4100)
        sink.setDuck(false)
        sink.write(loud, 0, loud.size)
        sink.abort(); sink.close()
    }
}
