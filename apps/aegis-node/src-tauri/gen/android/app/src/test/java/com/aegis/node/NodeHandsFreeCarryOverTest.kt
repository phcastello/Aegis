package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreeCarryOverTest {
    private val position = HandsFreePlaybackInterruption("c1", "t", "m1", "s", 0, 0L, null)

    @Test fun unheardMarkGoesOnceToTheNextOrdinaryTurnOfTheSameConversation() {
        val mark = HandsFreeUnheardMark().apply { keep(position) }
        assertEquals(position, mark.take("c1", interruption = false))
        assertNull(mark.take("c1", interruption = false))
    }

    @Test fun unheardMarkIsNotGivenToAnotherConversationOrAnInterruption() {
        assertNull(HandsFreeUnheardMark().apply { keep(position) }.take("other", interruption = false))
        assertNull(HandsFreeUnheardMark().apply { keep(position) }.take("c1", interruption = true))
    }
}
