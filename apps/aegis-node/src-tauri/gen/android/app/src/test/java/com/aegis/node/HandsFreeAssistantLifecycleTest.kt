package com.aegis.node

import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class HandsFreeAssistantLifecycleTest {
    @Test fun shutdownAllowsTheSameServiceToBecomeReadyAgain() {
        val lifecycle = HandsFreeAssistantLifecycle()
        val original = checkNotNull(lifecycle.onReady())
        assertTrue(lifecycle.ready)
        assertTrue(lifecycle.isCurrent(original))
        assertTrue(lifecycle.onShutdown())
        assertFalse(lifecycle.ready)
        assertFalse(lifecycle.isCurrent(original))
        val replacement = checkNotNull(lifecycle.onReady())
        assertTrue(lifecycle.ready)
        assertTrue(lifecycle.isCurrent(replacement))
        assertFalse(lifecycle.isCurrent(original))
        assertTrue(lifecycle.onShutdown())
    }

    @Test fun duplicatedCallbacksDoNotRepeatInitializationOrCleanup() {
        val lifecycle = HandsFreeAssistantLifecycle()
        assertFalse(lifecycle.onShutdown())
        assertNotNull(lifecycle.onReady())
        assertNull(lifecycle.onReady())
        assertTrue(lifecycle.onShutdown())
        assertFalse(lifecycle.onShutdown())
        assertFalse(lifecycle.onDestroy())
        assertNull(lifecycle.onReady())
        assertFalse(lifecycle.ready)
    }

    @Test fun lateReadyAfterDestroyCannotRestartCapture() {
        val lifecycle = HandsFreeAssistantLifecycle()
        val cycle = checkNotNull(lifecycle.onReady())
        assertTrue(lifecycle.onDestroy())
        assertNull(lifecycle.onReady())
        assertFalse(lifecycle.isCurrent(cycle))
        assertFalse(lifecycle.onShutdown())
        assertFalse(lifecycle.onDestroy())
        assertFalse(lifecycle.ready)
    }
}
