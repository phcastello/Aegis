package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.ZoneId
import java.time.ZonedDateTime

class NodeWidgetLinesTest {
  private val zone = ZoneId.of("America/Sao_Paulo")
  private fun at(day: Int, hour: Int, minute: Int = 0) = ZonedDateTime.of(2027, 1, day, hour, minute, 0, 0, zone).toInstant().toEpochMilli()

  @Test fun thereAre36LinesForTheDayAnd36ForTheNightNoneLongerThan34AndNoneRepeated() {
    assertEquals(36, NodeWidgetLines.day.size); assertEquals(36, NodeWidgetLines.night.size)
    (NodeWidgetLines.day + NodeWidgetLines.night).forEach { assertTrue(it, it.length <= NodeWidgetLines.MAX_LENGTH && it.isNotBlank()) }
    assertEquals(36, NodeWidgetLines.day.toSet().size); assertEquals(36, NodeWidgetLines.night.toSet().size)
  }

  @Test fun eachLineReturnsOnlyAfter36DaysAndNoLineRepeatsInBetween() {
    val lines = (0 until 36).map { NodeWidgetLines.at(at(1, 9) + it * 86_400_000L, zone) }
    assertEquals(36, lines.toSet().size)
    assertEquals(lines[0], NodeWidgetLines.at(at(1, 9) + 36 * 86_400_000L, zone))
    val nights = (0 until 36).map { NodeWidgetLines.at(at(1, 21) + it * 86_400_000L, zone) }
    assertEquals(36, nights.toSet().size)
  }

  @Test fun theLineChangesAtFiveAndAtSeventeenOnThePhonesClockAndNotBefore() {
    assertEquals(NodeWidgetLines.night[NodeWidgetLines.index(at(1, 4, 59), zone)], NodeWidgetLines.at(at(1, 4, 59), zone))
    assertTrue(NodeWidgetLines.isDay(at(2, 5), zone)); assertFalse(NodeWidgetLines.isDay(at(2, 4, 59), zone))
    assertTrue(NodeWidgetLines.isDay(at(2, 16, 59), zone)); assertFalse(NodeWidgetLines.isDay(at(2, 17), zone))
    assertNotEquals(NodeWidgetLines.at(at(2, 4, 59), zone), NodeWidgetLines.at(at(2, 5), zone))
  }

  @Test fun theNightOfAfterMidnightIsTheSameNightAsTheEveningBefore() {
    assertEquals(NodeWidgetLines.at(at(2, 23), zone), NodeWidgetLines.at(at(3, 3), zone))
    assertEquals(NodeWidgetLines.at(at(2, 17), zone), NodeWidgetLines.at(at(3, 4, 59), zone))
  }

  @Test fun theNextChangeIsTheNextFiveOrSeventeenAndAlwaysInTheFuture() {
    assertEquals(at(2, 5), NodeWidgetLines.nextChange(at(2, 4, 59), zone))
    assertEquals(at(2, 17), NodeWidgetLines.nextChange(at(2, 5), zone))
    assertEquals(at(3, 5), NodeWidgetLines.nextChange(at(2, 17), zone))
    for (minute in 0 until 24 * 60 step 7) assertTrue(NodeWidgetLines.nextChange(at(2, 0) + minute * 60_000L, zone) > at(2, 0) + minute * 60_000L)
  }

  @Test fun theChangeFollowsTheZoneOfThePhone() {
    val instant = at(2, 16, 30)
    assertTrue(NodeWidgetLines.isDay(instant, zone))
    assertFalse(NodeWidgetLines.isDay(instant, ZoneId.of("Europe/Lisbon")))
  }
}
