package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.time.ZoneId
import java.time.ZonedDateTime

/** W1b: the trip and the calendar on the widget. Names, places and hours are invented. */
class NodeWidgetTripsTest {
  private val zone = ZoneId.of("America/Sao_Paulo")
  private val node = "n"
  private fun at(day: Int, hour: Int = 0, minute: Int = 0) = ZonedDateTime.of(2027, 1, day, hour, minute, 0, 0, zone).toInstant().toEpochMilli()
  private val minute = 60_000L
  private var n = 0
  private fun id() = "00000000-0000-0000-0000-%012d".format(++n)

  private fun bus(start: Long, id: String = id(), title: String = "São Paulo → Campinas", place: String? = "Rodoviária do Tietê", details: String? = "plataforma 7, poltrona 12",
              lead: Int = 120, kind: String = "ground", check: String? = null, tz: String = "America/Sao_Paulo") =
    WidgetTrip(id, kind, title, place, details, start, tz, lead, check)
  private fun event(start: Long, title: String = "Dentista", id: String = id(), location: String? = "Rua das Flores, 120", link: String? = "https://www.google.com/calendar/event?eid=x", gmail: Boolean = false) =
    WidgetEvent(id, title, start, location, link, gmail)
  private fun go(trip: WidgetTrip, phase: String = "rang", notice: String = "go", generation: Long = 1, id: String = id()) =
    WidgetReminder(id, "Hora de ir: trajeto ${trip.title}", trip.startsAt - 120 * minute, phase, true, 1, generation, trip.startsAt - 120 * minute, 0, emptyList(), trip.id, notice)
  private fun scheduled(text: String, due: Long, id: String = id()) = WidgetReminder(id, text, due, "scheduled", false, 1, 1, null, 0, emptyList())
  private fun copy(trips: List<WidgetTrip> = emptyList(), events: List<WidgetEvent> = emptyList(), reminders: List<WidgetReminder> = emptyList(), fetchedAt: Long = at(5, 7)) =
    WidgetCopy(node, fetchedAt, reminders, null, reminders.filter { it.phase == "rang" }.associate { it.id to it.triggeredAt!! }, trips = trips, events = events)
  private fun screen(now: Long, c: WidgetCopy, pending: Set<String> = emptySet(), z: ZoneId = zone) = NodeWidgetState.compute(now, z, c, pending, true)

  // The approved sketch: "HORA DE IR / Ônibus às 14:30 / Plataforma 7 · Poltrona 12 · Rodoviária do Tietê / Sair até as 12:30".
  @Test fun theBusTicketOnTheTravelDayShowsDepartureAndWhatIsStoredAndTheTimeToLeave() {
    val t = bus(at(5, 14, 30)); val c = copy(listOf(t), fetchedAt = at(5, 12, 30))
    val s = screen(at(5, 12, 30), c)
    assertEquals("Hora de ir", s.label); assertEquals(WidgetTone.GOLD, s.tone); assertEquals("Ônibus às 14:30", s.title)
    assertEquals("Plataforma 7 · Poltrona 12 · Rodoviária do Tietê", s.detail); assertEquals(WidgetFooter("Sair até as ", "12:30", ""), s.footer)
    assertEquals(WidgetTap.App, s.tap); assertNull(s.answer); assertEquals(0, s.more)
  }

  @Test fun theHourToLeaveBeginsExactlyLeadMinutesBeforeAndEndsThirtyMinutesAfterTheDeparture() {
    val c = copy(listOf(bus(at(5, 14, 30))), fetchedAt = at(5, 14, 30))
    assertEquals("Hoje", screen(at(5, 12, 30) - 1, c).label)
    assertEquals("Hora de ir", screen(at(5, 12, 30), c).label)
    assertEquals("Hora de ir", screen(at(5, 15) - 1, c).label)
    assertTrue(screen(at(5, 15), c).isLine)
  }

  @Test fun theTravelDayStartsAtMidnightOfTheDayAndTheDayBeforeItIsTheNextThingWithin24Hours() {
    val c = copy(listOf(bus(at(6, 14, 30))), fetchedAt = at(5, 23))
    val before = screen(at(5, 23, 59), c); assertEquals("Amanhã", before.label); assertEquals("Ônibus às 14:30", before.title)
    val day = screen(at(6), c); assertEquals("Hoje", day.label); assertEquals(WidgetTone.ACCENT, day.tone)
    // Nothing else in the way: a reminder earlier the same day waits behind the ticket from midnight on.
    val withReminder = c.copy(reminders = listOf(scheduled("Pagar o boleto", at(6, 8))))
    assertEquals("Pagar o boleto", screen(at(5, 23, 59), withReminder).title); assertEquals("Ônibus às 14:30", screen(at(6), withReminder).title)
    assertEquals(1, screen(at(6), withReminder).more)
  }

  @Test fun aDepartureAtHalfPastMidnightStartsItsDayInThePlacesZoneAndThePhoneInAnotherZoneIsTold() {
    val t = bus(at(6, 0, 30)); val c = copy(listOf(t), fetchedAt = at(5, 23))
    assertEquals("Hoje", screen(at(6), c.copy(trips = listOf(t.copy(leadMinutes = 0)))).label)
    val lisbon = ZoneId.of("Europe/Lisbon")
    val far = screen(at(6, 0, 1), c.copy(trips = listOf(t.copy(leadMinutes = 0))), z = lisbon)
    assertEquals("Ônibus às 00:30 (hora do lugar)", far.title)
    assertEquals("Ônibus às 14:30", screen(at(5, 12, 30), copy(listOf(bus(at(5, 14, 30))))).title)
  }

  @Test fun theGoNoticeIsTheTicketItselfAndFeitoAnswersItAndAfterwardsTheCardStaysWithoutTheButton() {
    val t = bus(at(5, 14, 30)); val notice = go(t)
    val c = copy(listOf(t), reminders = listOf(notice), fetchedAt = at(5, 12, 30))
    val s = screen(at(5, 12, 31), c)
    assertEquals("Hora de ir", s.label); assertEquals(WidgetAnswer(notice.id, 1, 1), s.answer); assertEquals(0, s.more); assertFalse(s.snooze)
    val after = screen(at(5, 12, 32), c, pending = setOf(notice.id))
    assertEquals("Hora de ir", after.label); assertNull(after.answer); assertEquals(0, after.more)
    val answered = screen(at(5, 12, 33), c.copy(answered = mapOf(notice.id to WidgetAnswered(1, at(5, 12, 32)))))
    assertEquals("Ônibus às 14:30", answered.title); assertNull(answered.answer)
  }

  @Test fun aTripNoticeNeverShowsAsALineOfItsOwnNorAsAnUntimedTaskAndOnlyTheGoNoticeGivesFeito() {
    val t = bus(at(5, 14, 30)); val eve = go(t, notice = "eve"); val seen = go(t, phase = "seen", notice = "out")
    val c = copy(listOf(t), reminders = listOf(eve, seen), fetchedAt = at(5, 12, 30))
    val s = screen(at(5, 12, 31), c)
    assertEquals("Ônibus às 14:30", s.title); assertNull(s.answer); assertEquals(0, s.more); assertTrue(s.untimed.isEmpty())
    val alone = screen(at(5, 8), copy(reminders = listOf(eve)))
    assertTrue(alone.isLine)
  }

  @Test fun anUrgentReminderComesBeforeTheTicketAndTheTicketThenCountsInThePlusAndTheWindow() {
    val t = bus(at(5, 14, 30)); val beer = WidgetReminder(id(), "Tira a cerveja do freezer", at(5, 12, 35), "rang", true, 1, 1, at(5, 12, 35), 0, emptyList())
    val c = copy(listOf(t), reminders = listOf(go(t), beer), fetchedAt = at(5, 12, 35))
    val s = screen(at(5, 12, 36), c)
    assertEquals("Agora", s.label); assertEquals(1, s.more); assertEquals(listOf("Ônibus às 14:30"), s.now.map { it.title })
  }

  @Test fun twoBusesTheSameDayTheEarlierFirstAndTheLaterInTheFooter() {
    val c = copy(listOf(bus(at(5, 18), id = "b"), bus(at(5, 14, 30), id = "a")), fetchedAt = at(5, 8))
    val s = screen(at(5, 9), c)
    assertEquals("Ônibus às 14:30", s.title); assertEquals(WidgetFooter("Depois: ", "18:00", " Ônibus"), s.footer); assertEquals(1, s.more)
  }

  @Test fun whatIsNotStoredIsNeverShownAndTheRouteTakesItsPlace() {
    assertEquals("Plataforma 7 · Poltrona 12 · Rodoviária do Tietê", WidgetTripSource.detail(bus(0)))
    assertEquals("Plataforma 7 · Rodoviária do Tietê", WidgetTripSource.detail(bus(0, details = null, place = "Rodoviária do Tietê, plataforma 7")))
    assertEquals("Portão B12 · Assento 14C", WidgetTripSource.detail(bus(0, kind = "flight", place = null, details = "Portão: b12, assento 14c")))
    assertEquals("São Paulo → Campinas · Rodoviária do Tietê", WidgetTripSource.detail(bus(0, details = "reserva confirmada")))
    assertEquals("São Paulo → Campinas", WidgetTripSource.detail(bus(0, place = null, details = null)))
    assertEquals("Poltrona 12 · confira", WidgetTripSource.detail(bus(0, place = null, details = "poltrona 12", check = "a plataforma")))
    assertEquals("Poltrona 12 · Rodoviária do Tietê", WidgetTripSource.detail(bus(0, details = "código ABC123, poltrona 12")))
  }

  @Test fun theTitleSaysBusTrainFlightOrJustDeparture() {
    assertEquals("Ônibus", WidgetTripSource.noun(bus(0)))
    assertEquals("Ônibus", WidgetTripSource.noun(bus(0, place = "Rodoviaria de Sao Jose", title = "Sao Jose → Vitoria", details = null)))
    assertEquals("Trem", WidgetTripSource.noun(bus(0, place = "Estação da Luz", title = "Trem para Santos", details = null)))
    assertEquals("Voo", WidgetTripSource.noun(bus(0, kind = "flight", title = "São Paulo → Lisboa", place = "Aeroporto", details = null)))
    assertEquals("Saída", WidgetTripSource.noun(bus(0, title = "São Paulo → Campinas", place = "Terminal", details = null)))
  }

  @Test fun aLodgingIsOnlyEverTheNextThingAndHasNoHourToLeave() {
    val stay = bus(at(5, 15), kind = "lodging", title = "Hotel Central", place = "Rua Um, 10", details = null)
    val c = copy(listOf(stay), fetchedAt = at(5, 8))
    val s = screen(at(5, 9), c)
    assertEquals("Hoje", s.label); assertEquals("Hotel Central", s.title); assertEquals("Hoje às 15:00", s.detail)
    assertTrue(screen(at(5, 15), c.copy(fetchedAt = at(5, 15))).isLine)
    assertEquals("Hoje", screen(at(5, 14, 59), c).label)
  }

  @Test fun pastSeventyTwoHoursOnlyTheTripIsStillShownAndOtherwiseTheOldMessage() {
    val t = bus(at(8, 10, 30)); val c = copy(listOf(t), reminders = listOf(scheduled("Boleto", at(8, 9))), fetchedAt = at(4, 9))
    val s = screen(at(8, 9, 30), c)
    assertEquals("Ônibus às 10:30", s.title); assertEquals(0, s.more); assertEquals("sem conexão desde segunda", s.stale)
    assertEquals("Sem conexão desde segunda. Toque para abrir.", screen(at(8, 9, 30), c.copy(trips = emptyList())).title)
  }

  // --- The calendar ---
  @Test fun anAppointmentEntersAnHourBeforeCountsDownByFivesAndLeavesTenMinutesAfterItBegan() {
    val e = event(at(5, 15)); val c = copy(events = listOf(e), fetchedAt = at(5, 13), reminders = listOf(scheduled("Água da Kali", at(5, 20))))
    val early = screen(at(5, 14) - 1, c); assertEquals("Hoje", early.label); assertEquals("Hoje às 15:00 · Rua das Flores, 120", early.detail)
    val s = screen(at(5, 14), c)
    assertEquals("Em 60 min", s.label); assertEquals("Dentista", s.title); assertEquals("15:00 · Rua das Flores, 120", s.detail); assertEquals(WidgetTone.ACCENT, s.tone)
    assertEquals(WidgetTap.Link("https://www.google.com/calendar/event?eid=x"), s.tap); assertEquals(WidgetFooter("Depois: ", "20:00", " Água da Kali"), s.footer)
    // Rounds down: a label holds from its own multiple of five until one millisecond below the next one down.
    assertEquals("Em 55 min", screen(at(5, 14) + 1, c).label); assertEquals("Em 40 min", screen(at(5, 14, 20), c).label); assertEquals("Em 40 min", screen(at(5, 14, 20) - 30_000, c).label)
    assertEquals("Em 35 min", screen(at(5, 14, 20) + 1, c).label)
    assertEquals("Em 5 min", screen(at(5, 14, 54), c).label); assertEquals("Em 5 min", screen(at(5, 14, 55) - 1, c).label); assertEquals("Já vai começar", screen(at(5, 14, 55), c).label)
    assertEquals("Já vai começar", screen(at(5, 15) - 1, c).label); assertEquals("Começou", screen(at(5, 15), c).label)
    assertEquals("Começou", screen(at(5, 15, 10) - 1, c).label); assertEquals("Água da Kali", screen(at(5, 15, 10), c).title)
  }

  @Test fun theRedrawLandsOnEachFiveMinuteEdgeAndOnEveryEdgeOfTheTicket() {
    val c = copy(events = listOf(event(at(5, 15))), fetchedAt = at(5, 13, 30))
    assertEquals(at(5, 14, 20) + 1, screen(at(5, 14, 16), c).nextChangeAt)
    assertEquals(at(5, 14, 25) + 1, screen(at(5, 14, 20) + 1, c).nextChangeAt)
    assertEquals(at(5, 14, 55), screen(at(5, 14, 50) + 1, c).nextChangeAt)
    assertEquals(at(5, 15), screen(at(5, 14, 55), c).nextChangeAt)
    assertEquals(at(5, 15, 10), screen(at(5, 15), c).nextChangeAt)
    val trip = copy(listOf(bus(at(5, 14, 30))), fetchedAt = at(4, 23, 30))
    assertEquals(at(5), screen(at(4, 23, 40), trip).nextChangeAt)
    val day = trip.copy(fetchedAt = at(5, 11))
    assertEquals(at(5, 12, 30), screen(at(5, 9), day).nextChangeAt); assertEquals(at(5, 15), screen(at(5, 14, 40), day.copy(fetchedAt = at(5, 14))).nextChangeAt)
    listOf(at(5, 9), at(5, 12, 30), at(5, 14, 59), at(5, 15)).forEach { assertTrue(screen(it, day.copy(fetchedAt = it - 1)).nextChangeAt > it) }
  }

  @Test fun anAppointmentTheGoogleMadeFromAMailIsHiddenWhenAStoredTripItemIsWithinThirtyMinutes() {
    val mail = event(at(5, 14, 30), title = "Voo para Lisboa", gmail = true)
    val c = copy(events = listOf(mail), fetchedAt = at(5, 13, 40))
    assertEquals("Voo para Lisboa", screen(at(5, 13, 40), c).title)
    // 29 minutes apart: the same thing, so only the trip item is left. Exactly 30 (either side): two things.
    val near = screen(at(5, 13, 40), c.copy(trips = listOf(bus(at(5, 14, 59)))))
    assertEquals("Ônibus às 14:59", near.title); assertEquals(0, near.more)
    assertEquals(1, screen(at(5, 13, 40), c.copy(trips = listOf(bus(at(5, 15))))).more); assertEquals(1, screen(at(5, 13, 40), c.copy(trips = listOf(bus(at(5, 14))))).more)
    // Written by hand (not from a mail) it is never hidden by a trip item.
    val own = screen(at(5, 13, 40), copy(trips = listOf(bus(at(5, 14, 30), lead = 0)), events = listOf(event(at(5, 14, 30), title = "Reunião")), fetchedAt = at(5, 13, 40)))
    assertEquals("Reunião", own.title); assertEquals(1, own.more)
  }

  @Test fun anAppointmentAndAReminderWithTheSameTextAtTheSameMinuteAreOneThingAndTheRungReminderWins() {
    val e = event(at(5, 15), title = "Dentista — Dra. Ana"); val r = scheduled("dentista - dra ana", at(5, 15))
    val c = copy(events = listOf(e), reminders = listOf(r), fetchedAt = at(5, 13))
    val before = screen(at(5, 14, 30), c)
    assertEquals("Dentista — Dra. Ana", before.title); assertNull(before.answer); assertEquals(0, before.more)
    val rung = r.copy(phase = "rang", triggeredAt = at(5, 15), urgent = false)
    val after = screen(at(5, 15, 1), c.copy(reminders = listOf(rung), firstRang = mapOf(rung.id to at(5, 15))))
    assertEquals("Lembrete", after.label); assertEquals("dentista - dra ana", after.title); assertNotNull(after.answer); assertEquals(0, after.more)
    val other = screen(at(5, 14, 30), c.copy(reminders = listOf(r.copy(dueAt = at(5, 15, 1)))))
    assertEquals(1, other.more)
    assertEquals(1, screen(at(5, 14, 30), c.copy(reminders = listOf(r.copy(text = "Dentista Ana")))).more)
  }

  @Test fun aCalendarThatWasNotReadShowsNoEventsAndTheRestOfTheWidgetIsUntouched() {
    val c = copy(reminders = listOf(scheduled("Água da Kali", at(5, 20))), fetchedAt = at(5, 13))
    val s = screen(at(5, 14), c)
    assertEquals("Água da Kali", s.title); assertEquals(0, s.more)
  }

  // --- The copy ---
  private val tripId = "55555555-5555-5555-5555-555555555555"
  private fun tripJson(startsAt: String = "2027-01-05T17:30:00Z", zone: String = "America/Sao_Paulo") = JSONObject().put("id", tripId).put("kind", "ground").put("title", "São Paulo → Campinas")
    .put("place", "Rodoviária do Tietê").put("details", JSONObject.NULL).put("startsLocal", "2027-01-05T14:30").put("startZone", zone).put("startsAt", startsAt).put("leadMinutes", 120).put("check", JSONObject.NULL)
  private fun eventJson(link: Any? = "https://www.google.com/calendar/event?eid=x") = JSONObject().put("id", "ev1").put("title", "Dentista").put("start", "2027-01-05T18:00:00Z").put("end", "2027-01-05T19:00:00Z")
    .put("location", "Rua das Flores, 120").put("link", link ?: JSONObject.NULL).put("fromGmail", false)
  private fun answer(trips: List<JSONObject> = emptyList(), events: Any = JSONArray()) = JSONObject().put("reminders", JSONArray()).put("notice", JSONObject.NULL).put("shopping", JSONObject.NULL)
    .put("trips", JSONArray(trips)).put("events", events)
  private val t0 = at(5, 9)

  @Test fun tripsAndEventsBecomeACopyAndRoundTripThroughTheFile() {
    val notice = JSONObject().put("reminderId", "66666666-6666-6666-6666-666666666666").put("text", "Hora de ir").put("dueAt", "2027-01-05T15:30:00Z").put("phase", "rang").put("urgent", true).put("revision", 1)
      .put("generation", 1).put("triggeredAt", "2027-01-05T15:30:00Z").put("returns", 0).put("items", JSONArray()).put("tripItemId", tripId).put("tripNotice", "go")
    val body = answer(listOf(tripJson()), JSONArray(listOf(eventJson()))).put("reminders", JSONArray(listOf(notice)))
    val copy = NodeWidgetCopyRules.merge(null, node, body, t0, t0 + 1000).first!!
    assertEquals(1, copy.trips.size); assertEquals("Rodoviária do Tietê", copy.trips[0].place); assertNull(copy.trips[0].details); assertEquals(120, copy.trips[0].leadMinutes)
    assertEquals(tripId, copy.reminders[0].tripItemId); assertEquals("go", copy.reminders[0].tripNotice)
    assertEquals("Dentista", copy.events[0].title); assertEquals("https://www.google.com/calendar/event?eid=x", copy.events[0].link)
    assertEquals(copy, NodeWidgetCopyRules.fromJson(JSONObject(NodeWidgetCopyRules.toJson(copy).toString())))
  }

  @Test fun aFileWrittenBeforeTripsAndTheCalendarJoinedStillReadsAndHasNeither() {
    val old = NodeWidgetCopyRules.toJson(copy(listOf(bus(at(5, 14, 30))), listOf(event(at(5, 15))))).also { it.remove("trips"); it.remove("events") }
    val read = NodeWidgetCopyRules.fromJson(JSONObject(old.toString()))
    assertTrue(read.trips.isEmpty()); assertTrue(read.events.isEmpty())
  }

  @Test fun aTripTheServerNoLongerSendsIsGoneAndACancelledOneWithIt() {
    val first = NodeWidgetCopyRules.merge(null, node, answer(listOf(tripJson())), t0, t0 + 1).first!!
    assertEquals(1, first.trips.size)
    assertTrue(NodeWidgetCopyRules.merge(first, node, answer(), t0 + 2, t0 + 3).first!!.trips.isEmpty())
  }

  @Test fun eventsTheServerCouldNotReadKeepTheOnesThePhoneHadAndAnEmptyListReplacesThem() {
    val first = NodeWidgetCopyRules.merge(null, node, answer(events = JSONArray(listOf(eventJson()))), t0, t0 + 1).first!!
    val unread = answer().put("events", JSONObject.NULL)
    assertEquals(1, NodeWidgetCopyRules.merge(first, node, unread, t0 + 2, t0 + 3).first!!.events.size)
    assertEquals(1, NodeWidgetCopyRules.merge(first, node, unread.also { it.remove("events") }, t0 + 2, t0 + 3).first!!.events.size)
    assertTrue(NodeWidgetCopyRules.merge(first, node, answer(), t0 + 2, t0 + 3).first!!.events.isEmpty())
  }

  @Test fun onlyAnHttpsGoogleAddressLeavesTheAppAndABadZoneRefusesTheWholeAnswer() {
    fun link(u: Any?) = NodeWidgetCopyRules.merge(null, node, answer(events = JSONArray(listOf(eventJson(u)))), t0, t0 + 1).first!!.events[0].link
    assertNull(link("http://www.google.com/calendar/event?eid=x")); assertNull(link("https://evil.example/www.google.com")); assertNull(link("https://google.com.evil.example/x"))
    assertNull(link("javascript:alert(1)")); assertNull(link(null)); assertEquals("https://calendar.google.com/x", link("https://calendar.google.com/x"))
    try { NodeWidgetCopyRules.merge(null, node, answer(listOf(tripJson(zone = "Mars/Olympus"))), t0, t0 + 1); fail("a zone nobody knows must refuse the answer") } catch (_: java.time.DateTimeException) { }
  }
}
