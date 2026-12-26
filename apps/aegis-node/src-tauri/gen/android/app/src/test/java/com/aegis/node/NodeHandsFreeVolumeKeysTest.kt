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

    @Test fun beginAloneOpensNoSession() {
        val port = FakePort()
        val keys = HandsFreeVolumeKeys(port)
        keys.begin()
        assertTrue(keys.active)
        assertEquals(0, port.opened)
    }

    @Test fun sessionLivesOnlyWhileHeldAndAlwaysCloses() {
        val port = FakePort()
        val keys = HandsFreeVolumeKeys(port)
        keys.begin()
        keys.hold(true); keys.hold(true)
        keys.hold(false); keys.hold(false)
        assertEquals(1, port.opened)
        assertEquals(1, port.closed)
        keys.hold(true); keys.end(); keys.end()
        assertFalse(keys.active)
        assertEquals(2, port.opened)
        assertEquals(2, port.closed)
    }

    @Test fun holdAfterEndOrBeforeBeginOpensNothing() {
        val port = FakePort()
        val keys = HandsFreeVolumeKeys(port)
        keys.hold(true)
        keys.begin(); keys.end()
        keys.hold(true)
        assertEquals(0, port.opened)
    }

    @Test fun refusedSessionLeavesTheAnswerWorkingAndCanRetry() {
        val port = FakePort(failOpen = true)
        val keys = HandsFreeVolumeKeys(port)
        keys.begin()
        keys.hold(true)
        assertTrue(keys.active)
        keys.hold(false)
        assertEquals(0, port.closed)
        keys.hold(true)
        assertEquals(2, port.opened)
    }
}
