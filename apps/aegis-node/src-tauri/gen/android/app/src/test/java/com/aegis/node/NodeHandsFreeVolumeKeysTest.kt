package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreeVolumeKeysTest {
    private class FakePort(val failOpen: Boolean = false) : HandsFreeVolumeSessionPort {
        var opened = 0
        var closed = 0
        override fun open() { opened++; if (failOpen) error("refused") }
        override fun close() { closed++ }
    }

    @Test fun opensOnceAndAlwaysCloses() {
        val port = FakePort()
        val keys = HandsFreeVolumeKeys(port)
        keys.begin(); keys.begin()
        assertTrue(keys.active)
        keys.end(); keys.end()
        assertFalse(keys.active)
        assertEquals(1, port.opened)
        assertEquals(1, port.closed)
    }

    @Test fun endBeforeBeginDoesNothing() {
        val port = FakePort()
        HandsFreeVolumeKeys(port).end()
        assertEquals(0, port.closed)
    }

    @Test fun refusedSessionLeavesTheAnswerWorkingAndInactive() {
        val port = FakePort(failOpen = true)
        val keys = HandsFreeVolumeKeys(port)
        keys.begin()
        assertFalse(keys.active)
    }
}
