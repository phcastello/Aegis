package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class NodeSpokenReminderTest {
  private val open = SpokenDeviceState(enabled = true, ringerNormal = true, interruptionsAllowed = true, inCall = false, handsFreeOpen = false)

  @Test fun everyGateKeepsTheSpeechSilentWithItsOwnReason() {
    assertNull(spokenBlockReason(open))
    assertEquals("spoken_off", spokenBlockReason(open.copy(enabled = false)))
    assertEquals("output_muted", spokenBlockReason(open.copy(ringerNormal = false)))
    assertEquals("do_not_disturb", spokenBlockReason(open.copy(interruptionsAllowed = false)))
    assertEquals("in_call", spokenBlockReason(open.copy(inCall = true)))
    assertEquals("hands_free_open", spokenBlockReason(open.copy(handsFreeOpen = true)))
  }

  @Test fun theSwitchIsReportedBeforeAnyOtherGate() {
    assertEquals("spoken_off", spokenBlockReason(SpokenDeviceState(false, false, false, true, true)))
  }

  @Test fun theRoutesFallBackFromServiceToScreenToVisualOnly() {
    assertEquals(SpokenRoute.Service, nextSpokenRoute(null, fullScreenAllowed = true))
    assertEquals(SpokenRoute.Screen, nextSpokenRoute(SpokenRoute.Service, fullScreenAllowed = true))
    assertEquals(SpokenRoute.Visual, nextSpokenRoute(SpokenRoute.Service, fullScreenAllowed = false))
    assertEquals(SpokenRoute.Visual, nextSpokenRoute(SpokenRoute.Screen, fullScreenAllowed = true))
  }

  @Test fun theClaimWaitsForTheComputersElection() {
    assertEquals(7_000L, spokenClaimDelay(0))
    assertEquals(2_500L, spokenClaimDelay(4_500))
    assertEquals(0L, spokenClaimDelay(9_000))
    assertEquals(7_000L, spokenClaimDelay(-5))
  }

  @Test fun aRefusedAudioFocusIsABackgroundBlockAndOtherErrorsArePlaybackFailures() {
    assertEquals("background_blocked", spokenFailureReason(IllegalStateException("audio_focus_unavailable")))
    assertEquals("background_blocked", spokenFailureReason(RuntimeException("wrapped", IllegalStateException("audio_focus_unavailable"))))
    assertEquals("playback_failed", spokenFailureReason(java.io.IOException("reset")))
  }
}
