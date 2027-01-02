package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.time.ZoneId

class NodeHomeNetworkTest {
  @Test fun aVpnUsingWifiCanBeIdentified() {
    assertTrue(hasHomeWifiRoute(internet = true, wifi = true, vpn = true) { error("Wi-Fi is already reported") })
    assertTrue(hasHomeWifiRoute(internet = true, wifi = false, vpn = true) { true })
  }

  @Test fun mobileOnlyOrUnconfirmedRoutesCannotIdentifyHomeWifi() {
    assertFalse(hasHomeWifiRoute(internet = true, wifi = false, vpn = true) { false })
    assertFalse(hasHomeWifiRoute(internet = true, wifi = false, vpn = false) { error("This route is not a VPN") })
    assertFalse(hasHomeWifiRoute(internet = false, wifi = true, vpn = false) { error("This route has no Internet") })
    assertTrue(hasHomeWifiRoute(internet = true, wifi = true, vpn = false) { error("This route is directly on Wi-Fi") })
  }

  @Test fun onlyKnownSsidAndAccessPointCanConfirmHome() {
    val livingRoom = checkNotNull(HomeWifiIdentity.read("\" rede privada \"", "A8:01:02:03:04:05"))
    val mesh = checkNotNull(HomeWifiIdentity.read(" rede privada ", "a8:01:02:03:04:06"))
    val public = checkNotNull(HomeWifiIdentity.read("rede publica", "a8:01:02:03:04:05"))

    assertEquals("unknown", livingRoom.presence(emptySet()))
    assertEquals("home", livingRoom.presence(setOf(livingRoom.key)))
    assertEquals("unknown", mesh.presence(setOf(livingRoom.key)))
    assertEquals("home", mesh.presence(setOf(livingRoom.key, mesh.key)))
    assertEquals("away", public.presence(setOf(livingRoom.key, mesh.key)))
    assertFalse(livingRoom.key.contains(" rede privada "))
    assertFalse(livingRoom.key.contains("a8:01:02:03:04:05"))
  }

  @Test fun redactedOrDisconnectedWifiNeverConfirmsPresence() {
    for (ssid in listOf(null, "", "\"\"", "<unknown ssid>")) {
      assertNull(HomeWifiIdentity.read(ssid, "a8:01:02:03:04:05"))
    }
    for (bssid in listOf(null, "invalid", "00:00:00:00:00:00", "02:00:00:00:00:00", "ff:ff:ff:ff:ff:ff")) {
      assertNull(HomeWifiIdentity.read("casa", bssid))
    }
  }

  @Test fun aSecondSsidCanBeRegisteredIndependentlyOfMeshPoints() {
    val first = checkNotNull(HomeWifiIdentity.read("\"Casa principal\"", "a8:01:02:03:04:05"))
    val extender = checkNotNull(HomeWifiIdentity.read("Casa principal", "a8:01:02:03:04:08"))
    val second = checkNotNull(HomeWifiIdentity.read("Outra rede autorizada", "a8:01:02:03:04:05"))
    val all = setOf(first.key, extender.key, second.key)

    assertEquals(first.networkId, extender.networkId)
    assertNotEquals(first.networkId, second.networkId)
    assertEquals("Casa principal", first.displayName)
    assertEquals("home", second.presence(all))
    val remaining = all.filterNot { it.startsWith("${first.networkId}:") }.toSet()
    assertEquals("away", extender.presence(remaining))
    assertEquals("home", second.presence(remaining))
  }

  @Test fun houseSchedulesCanDifferAndQuietAudioStartsBeforePlaybackCouldCrossTheBoundary() {
    val zone = ZoneId.of("America/Sao_Paulo")
    val lateHome = HomeQuietHours(0, 8 * 60)
    val otherHome = HomeQuietHours.Default
    val evening = Instant.parse("2026-12-03T01:30:00Z")
    assertFalse(lateHome.requiresPrivateAudio(evening, zone))
    assertTrue(otherHome.requiresPrivateAudio(evening, zone))
    assertFalse(lateHome.requiresPrivateAudio(Instant.parse("2026-12-03T02:58:59Z"), zone))
    assertTrue(lateHome.requiresPrivateAudio(Instant.parse("2026-12-03T02:59:00Z"), zone))
    assertTrue(lateHome.requiresPrivateAudio(Instant.parse("2026-12-03T10:59:59Z"), zone))
    assertFalse(lateHome.requiresPrivateAudio(Instant.parse("2026-12-03T11:00:00Z"), zone))
  }

  @Test fun reversedHoursCoverOvernightAndLocalClockTransitionsPreserveQuietAudio() {
    val zone = ZoneId.of("America/New_York")
    val repeatedHour = HomeQuietHours(60, 120)
    assertTrue(repeatedHour.requiresPrivateAudio(Instant.parse("2026-11-01T05:30:00Z"), zone))
    assertTrue(repeatedHour.requiresPrivateAudio(Instant.parse("2026-11-01T06:30:00Z"), zone))
    assertFalse(repeatedHour.requiresPrivateAudio(Instant.parse("2026-11-01T07:00:00Z"), zone))
    val skippedHour = HomeQuietHours(120, 180)
    assertFalse(skippedHour.requiresPrivateAudio(Instant.parse("2026-03-08T06:59:45Z"), zone))
    assertTrue(HomeQuietHours.Default.requiresPrivateAudio(Instant.parse("2026-03-08T06:59:45Z"), zone))
  }

  @Test fun invalidOrIdenticalQuietBoundariesCannotBeSaved() {
    for ((start, end) in listOf(0 to 0, -1 to 30, 60 to 1440)) {
      assertTrue(runCatching { HomeQuietHours(start, end) }.isFailure)
    }
  }
}
