package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreePresentationTest {
    @Test fun initiallyOffCanWakeOnlyOnceWithoutRearmingForContinuationOrWindowRecreation() {
        val policy=HandsFreePresentationPolicy()
        assertEquals(HandsFreePresentationPolicy.Decision(true,true),policy.begin("one",true))
        assertEquals(HandsFreePresentationPolicy.Decision(false,true),policy.begin("one",true))
        policy.screenOff()
        assertEquals(HandsFreePresentationPolicy.Decision(false,false),policy.begin("one",true))
        assertEquals(HandsFreePresentationPolicy.Decision(true,true),policy.begin("two",true))
    }
    @Test fun initiallyInteractiveNeverWakesForAnotherPresentationAndScreenOffIsHonored() {
        val policy=HandsFreePresentationPolicy()
        assertEquals(HandsFreePresentationPolicy.Decision(false,true),policy.begin("one",false))
        policy.screenOff()
        assertEquals(HandsFreePresentationPolicy.Decision(false,false),policy.begin("one",false))
        assertEquals(HandsFreePresentationPolicy.Decision(false,false),policy.begin("one",true))
        assertEquals(HandsFreePresentationPolicy.Decision(false,true),policy.begin("two",false))
    }
    @Test fun screenOffBetweenActivationAndMainThreadPresentationPreventsThePendingWake() {
        val policy=HandsFreePresentationPolicy()
        policy.accepted("one");policy.screenOff()
        assertEquals(HandsFreePresentationPolicy.Decision(false,false),policy.begin("one",true))
    }
    @Test fun temporaryPartialsBoundMemoryAndUpdatesWithoutHoldingAHistory() {
        var time=0L
        val limiter=HandsFreePartialDisplayLimiter{time}
        assertEquals("a".repeat(240),limiter.offer("a".repeat(10000)))
        assertNull(limiter.offer("second"))
        time=100
        assertEquals("second",limiter.offer("second"))
        time=200
        assertNull(limiter.offer("second"))
        assertEquals("line one line two",limiter.offer("line one\nline two"))
        limiter.clear()
        assertEquals("new session",limiter.offer("new session"))
    }

    @Test fun spokenResearchShowsPanelAndWakesOnlyAnOffScreen() {
        assertEquals(ResearchPanelDecision.Result(true,true),ResearchPanelDecision.decide(cancelled=false,interactive=false))
        // Locked with the screen on, panel closed, or another app in use: shown, no wake.
        assertEquals(ResearchPanelDecision.Result(true,false),ResearchPanelDecision.decide(cancelled=false,interactive=true))
        assertEquals(ResearchPanelDecision.Result(false,false),ResearchPanelDecision.decide(cancelled=true,interactive=false))
    }
    @Test fun researchPanelWakesTheScreenOncePerSpokenAnswer() {
        val policy=HandsFreePresentationPolicy()
        policy.accepted("research")
        assertTrue(policy.begin("research",true).wakeScreen)
        assertFalse(policy.begin("research",true).wakeScreen)
    }

    private fun ResearchPanelRequests.ask(session:String="one",cancelled:Boolean=false,speaking:Boolean=true,screenTurnedOff:Boolean=false)=
        next(session,cancelled,speaking,screenTurnedOff)
    @Test fun undrawnResearchPanelIsAskedForAgainUpToThreeRequestsInTotal() {
        val panel=ResearchPanelRequests().apply{begin("one")}
        assertEquals(2,panel.ask())
        assertEquals(3,panel.ask())
        assertNull(panel.ask())
    }
    @Test fun researchPanelDrawnOnceIsNeverAskedForAgain() {
        val first=ResearchPanelRequests().apply{begin("one");drawn("one")}
        assertNull(first.ask())
        first.begin("one")
        assertNull(first.ask())
        val retried=ResearchPanelRequests().apply{begin("one")}
        assertEquals(2,retried.ask())
        retried.drawn("one")
        assertNull(retried.ask())
    }
    @Test fun dismissedCancelledOrFinishedResearchPanelIsNeverAskedForAgain() {
        val panel=ResearchPanelRequests().apply{begin("one")}
        // Touch outside, back and the stop button cancel the session; the screen has its own signal.
        assertNull(panel.ask(cancelled=true))
        assertNull(panel.ask(screenTurnedOff=true))
        assertNull(panel.ask(speaking=false))
        assertEquals(2,panel.ask())
    }
    @Test fun anotherSessionStopsTheOldRetryAndStartsItsOwnCount() {
        val panel=ResearchPanelRequests().apply{begin("one");ask();ask();begin("two")}
        assertNull(panel.ask("one"))
        panel.drawn("one")
        assertEquals(2,panel.ask("two"))
    }
    @Test fun screenTurnedOffBelongsToTheSessionThatWasShowing() {
        val policy=HandsFreePresentationPolicy()
        policy.accepted("one")
        assertFalse(policy.turnedOff("one"))
        policy.screenOff()
        assertTrue(policy.turnedOff("one"))
        assertFalse(policy.turnedOff("two"))
        policy.accepted("two")
        assertFalse(policy.turnedOff("two"))
    }
}
