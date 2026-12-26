package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreeUnheardTest {
    private val position = HandsFreePlaybackInterruption("c", "t", "m", "s", 0, 0L, null)

    @Test fun aMissIsRetriedAndTheSuccessIsReported() {
        var calls = 0; val pauses = mutableListOf<Long>()
        assertTrue(sendUnheardWithRetry(position, { calls++; if (calls < 3) error("not stored yet") }, { pauses.add(it) }))
        assertEquals(3, calls); assertEquals(2, pauses.size)
    }

    @Test fun givingUpIsReportedAfterTheLastAttempt() {
        var calls = 0
        assertFalse(sendUnheardWithRetry(position, { calls++; error("down") }, { }))
        assertEquals(3, calls)
    }
}
