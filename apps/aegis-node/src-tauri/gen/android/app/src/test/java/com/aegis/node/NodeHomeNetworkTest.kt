package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertNotEquals
import org.junit.Test

class NodeHomeNetworkTest {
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
}
