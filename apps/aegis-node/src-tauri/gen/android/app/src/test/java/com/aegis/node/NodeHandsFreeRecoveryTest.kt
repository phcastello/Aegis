package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreeRecoveryTest {
    private val position = HandsFreePlaybackInterruption("c1", "t", "m1", "s", 0, 0L, null)
    private val prepared = PreparedVoiceInterruption(VoiceInterruptionContext("v", "c1", null, position, null), "t", "r")

    @Test fun replacementThatEndsInEachKindOfNothingSendsHerBackToTheOldAnswer() {
        fun kind(turn: HandsFreeTurn?, failed: Boolean = false, cancelled: Boolean = false) =
            HandsFreeReplacementRecovery.after(prepared, turn, failed, cancelled)?.reason
        assertEquals("not_directed", kind(HandsFreeTurn("c1", false, false, ignored = true)))
        assertEquals("empty", kind(HandsFreeTurn("c1", false, false)))
        assertEquals("error", kind(null, failed = true))
        assertEquals("m1", HandsFreeReplacementRecovery.after(prepared, null, true, false)?.assistantMessageId)
    }

    @Test fun replacementThatAnsweredStoppedOrWasCancelledDoesNotRecover() {
        assertNull(HandsFreeReplacementRecovery.after(prepared, HandsFreeTurn("c1", true, true), false, false))
        assertNull(HandsFreeReplacementRecovery.after(prepared, HandsFreeTurn("c1", false, false, readingStopped = true), false, false))
        assertNull(HandsFreeReplacementRecovery.after(prepared, null, true, true))
        assertNull(HandsFreeReplacementRecovery.after(null, null, true, false))
    }
}
