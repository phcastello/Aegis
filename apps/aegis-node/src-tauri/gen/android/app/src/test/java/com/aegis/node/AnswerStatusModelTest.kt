package com.aegis.node

import java.util.UUID
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AnswerStatusModelTest {
    private var wall = 1_000_000L
    private var up = 100_000L
    private fun model() = AnswerStatusModel({ wall }, { up })
    private fun id() = UUID.randomUUID().toString()
    private val chat = id()

    @Test fun startThenEndClearsIt() {
        val m = model(); val w = id()
        m.receive(w, chat, "thinking", 1, wall + 60_000, null)
        assertEquals(1, m.shown(null)!!.count)
        m.receive(w, chat, "stopped", 2, wall + 60_000, null)
        assertNull(m.shown(null))
    }

    @Test fun anAnswerTheHandsFreeSpokeNeverGetsAReadyNoticeWhateverTheOrder() {
        val m = model(); val w = id()
        m.receive(w, chat, "researching", 1, wall + 60_000, null)
        // The phone spoke it first; the later "done" from the server is not news.
        assertNull(m.receive(w, chat, "spoken", Long.MAX_VALUE, 0, null))
        assertNull(m.shown(null))
        assertNull(m.receive(w, chat, "done", 5, wall + 60_000, null))
        // A "done" with no speech on this phone still says ready, and the ongoing one is gone with it.
        val other = id()
        m.receive(other, chat, "researching", 1, wall + 60_000, null)
        assertEquals(chat, m.receive(other, chat, "done", 2, wall + 60_000, null))
        assertNull(m.shown(null))
    }

    @Test fun anEndThatArrivesBeforeTheStartWins() {
        val m = model(); val w = id()
        m.receive(w, chat, "failed", 2, wall + 60_000, null)
        m.receive(w, chat, "thinking", 1, wall + 60_000, null)
        assertNull(m.shown(null))
    }

    @Test fun staleOrDuplicatePhaseIsIgnoredAndNewerPhaseWins() {
        val m = model(); val w = id()
        m.receive(w, chat, "researching", 2, wall + 60_000, null)
        m.receive(w, chat, "thinking", 1, wall + 60_000, null)
        assertTrue(m.shown(null)!!.researching)
    }

    @Test fun unknownPhaseFromAFutureServerIsIgnored() {
        val m = model()
        m.receive(id(), chat, "dreaming", 1, wall + 60_000, null)
        assertNull(m.shown(null))
    }

    @Test fun lostEndDisappearsAtTheServerBoundAndTheNotificationTimesOutWithIt() {
        val m = model(); val w = id()
        m.receive(w, chat, "thinking", 1, wall + 120_000, null)
        assertEquals(120_000L, m.shown(null)!!.timeoutMs)
        wall += 120_001
        assertNull(m.shown(null))
    }

    @Test fun severalWorksAreOneNotificationWithoutAConversation() {
        val m = model(); val other = id()
        m.receive(id(), chat, "thinking", 1, wall + 60_000, null)
        m.receive(id(), other, "researching", 1, wall + 90_000, null)
        val shown = m.shown(null)!!
        assertEquals(2, shown.count); assertNull(shown.conversationId); assertFalse(shown.researching)
        assertEquals(90_000L, shown.timeoutMs)
    }

    @Test fun oneWorkOpensItsConversation() {
        val m = model()
        m.receive(id(), chat, "thinking", 1, wall + 60_000, null)
        assertEquals(chat, m.shown(null)!!.conversationId)
    }

    @Test fun hiddenWhileTheAppIsOpenOnThatConversationOnly() {
        val m = model(); val other = id()
        m.receive(id(), chat, "thinking", 1, wall + 60_000, null)
        assertNull(m.shown(chat))
        assertEquals(1, m.shown(other)!!.count)
        assertEquals(1, m.shown(null)!!.count)
    }

    @Test fun readyIsAskedOnceAndOnlyWhenTheOwnerIsNotLooking() {
        val m = model(); val w = id()
        m.receive(w, chat, "thinking", 1, wall + 60_000, null)
        assertNull(m.receive(w, chat, "done", 2, wall + 60_000, chat))
        val again = id()
        assertEquals(chat, m.receive(again, chat, "done", 2, wall + 60_000, null))
        assertNull(m.receive(again, chat, "done", 3, wall + 60_000, null))
    }

    @Test fun spokenStoppedAndFailedAnswersGetNoReadyNotice() {
        val m = model()
        for (phase in listOf("spoken", "stopped", "failed")) assertNull(m.receive(id(), chat, phase, 2, wall + 60_000, null))
    }

    @Test fun aPhoneRestartDropsWorksButKeepsWhatEnded() {
        val m = model(); val live = id(); val done = id()
        m.receive(live, chat, "thinking", 1, wall + 600_000, null)
        m.receive(done, chat, "done", 2, wall + 600_000, null)
        val saved = m.encode()
        up = 5_000 // uptime restarted below the time the work was seen
        val after = model().also { it.decode(saved) }
        assertNull(after.shown(null))
        after.receive(done, chat, "thinking", 1, wall + 600_000, null)
        assertNull(after.shown(null))
    }

    @Test fun reconcileDropsWhatTheServerNoLongerListsButNotFreshNews() {
        val m = model(); val old = id(); val fresh = id()
        m.receive(old, chat, "thinking", 1, wall + 600_000, null)
        up += 20_000
        m.receive(fresh, chat, "thinking", 1, wall + 600_000, null)
        m.reconcile(emptySet())
        assertEquals(1, m.shown(null)!!.count)
        assertNotNull(m.shown(null)!!.conversationId)
    }

    @Test fun savedStateRoundTripsAndCarriesNoText() {
        val m = model(); val w = id()
        m.receive(w, chat, "researching", 4, wall + 60_000, null)
        val text = m.encode()
        assertTrue(text.split("|").size >= 7)
        val back = model().also { it.decode(text) }
        assertTrue(back.shown(null)!!.researching)
    }
}
