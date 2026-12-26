package com.aegis.node

import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.ExecutionException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/** Reproduces a held answer that never ends: the sink must not stay paused when the device refuses to play again. */
class NodeHandsFreePauseRecoveryTest {
    @Test fun failedResumeEndsTheStreamInsteadOfHoldingTheWriterForever() {
        val backing = NodeHandsFreePcmStreamTest.Device(autoPlay = false, capacityFrames = 2)
        var failPlay = false
        val device = object : HandsFreePcmDevice by backing {
            override fun play() { if (failPlay) throw IllegalStateException("track_invalid"); backing.play() }
        }
        val sink = HandsFreeStreamingPcmSink({ device })
        val executor = Executors.newSingleThreadExecutor()
        try {
            val writer = executor.submit { sink.write(ByteArray(40), 0, 40); sink.finish() }
            assertTrue(backing.backpressured.await(5, TimeUnit.SECONDS))
            assertTrue(sink.pausePlayback())
            failPlay = true
            try { sink.resumePlayback() } catch (_: Exception) { }
            // Today the writer is still waiting for a resume that can no longer happen.
            try { writer.get(3, TimeUnit.SECONDS) } catch (_: ExecutionException) { return }
            fail("writer finished without error")
        } finally { sink.abort(); sink.close(); executor.shutdownNow() }
    }
}
