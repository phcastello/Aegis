package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class NodeHandsFreeContinuityTest {
    @Test fun freshWakeStartsWithoutADestinationImmediatelyAfterAnOrdinaryResponse() {
        val continuity = HandsFreeConversationContinuity()
        val original = continuity.activate("identity-A")
        assertNull(original.conversationId)
        assertTrue(continuity.canCompletePlayback(original, "identity-A"))
        continuity.end(original)

        assertNull(continuity.activate("identity-A").conversationId)
    }

    @Test fun anEstablishedDestinationBelongsOnlyToItsActivation() {
        val continuity = HandsFreeConversationContinuity()
        val explicit = continuity.activate("identity-A", "chat-research")
        assertEquals("chat-research", explicit.conversationId)
        assertTrue(continuity.canCompletePlayback(explicit, "identity-A"))
        continuity.end(explicit)

        assertNull(continuity.activate("identity-A").conversationId)
    }

    @Test fun continuationCanKeepUsingItsCurrentActivation() {
        val continuity = HandsFreeConversationContinuity()
        val activeSession = continuity.activate("identity-A")
        assertTrue(continuity.canCompletePlayback(activeSession, "identity-A"))
        assertTrue(continuity.canCompletePlayback(activeSession, "identity-A"))
        continuity.end(activeSession)
        assertFalse(continuity.canCompletePlayback(activeSession, "identity-A"))
    }

    @Test fun anExplicitDestinationRequiresAPinnedIdentity() {
        val continuity = HandsFreeConversationContinuity()
        val unpaired = continuity.activate(null, "chat-research")
        assertNull(unpaired.conversationId)
        assertFalse(continuity.canCompletePlayback(unpaired, null))
    }

    @Test fun identityChangeCredentialRotationAndRevocationInvalidateTheActivation() {
        for (next in listOf("identity-B", "identity-A-rotated-credential", null)) {
            val continuity = HandsFreeConversationContinuity()
            val old = continuity.activate("identity-A", "chat-research")
            continuity.identityChanged(next)
            assertFalse(continuity.canCompletePlayback(old, "identity-A"))
            assertNull(continuity.activate("identity-A").conversationId)
        }
    }

    @Test fun aPlaybackCompletionWithTheWrongIdentityCannotBeRetriedOnTheOldActivation() {
        val continuity = HandsFreeConversationContinuity()
        val original = continuity.activate("identity-A", "chat-research")
        assertFalse(continuity.canCompletePlayback(original, "identity-B"))
        assertFalse(continuity.canCompletePlayback(original, "identity-A"))
        assertNull(continuity.activate("identity-B").conversationId)
    }

    @Test fun explicitStopEndsOwnership() {
        val continuity = HandsFreeConversationContinuity()
        val original = continuity.activate("identity-A", "chat-research")
        continuity.invalidate()
        assertFalse(continuity.canCompletePlayback(original, "identity-A"))
        assertNull(continuity.activate("identity-A").conversationId)
    }

    @Test fun delayedCompletionAfterCancellationCannotAffectTheNextActivation() {
        val continuity = HandsFreeConversationContinuity()
        val lock = Any()
        val ready = CountDownLatch(1)
        val proceed = CountDownLatch(1)
        val old = continuity.activate("identity-A", "chat-research")
        val executor = Executors.newSingleThreadExecutor()
        try {
            val late = executor.submit<Boolean> {
                ready.countDown()
                check(proceed.await(5, TimeUnit.SECONDS))
                synchronized(lock) { continuity.canCompletePlayback(old, "identity-A") }
            }
            assertTrue(ready.await(5, TimeUnit.SECONDS))
            val next = synchronized(lock) {
                continuity.end(old)
                continuity.activate("identity-A")
            }
            proceed.countDown()
            assertFalse(late.get(5, TimeUnit.SECONDS))
            synchronized(lock) {
                assertNull(next.conversationId)
                assertTrue(continuity.canCompletePlayback(next, "identity-A"))
            }
        } finally {
            proceed.countDown()
            executor.shutdownNow()
        }
    }
}
