package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.ZoneId
import java.time.ZonedDateTime

class NodeWidgetStateTest {
  private val zone = ZoneId.of("America/Sao_Paulo")
  private val node = "n"
  private fun at(day: Int, hour: Int, minute: Int = 0) = ZonedDateTime.of(2027, 1, day, hour, minute, 0, 0, zone).toInstant().toEpochMilli()
  private val minute = 60_000L
  private val hour = 60 * minute

  private var n = 0
  private fun id() = "00000000-0000-0000-0000-%012d".format(++n)
  private fun rang(text: String, ringAt: Long, urgent: Boolean = false, generation: Long = 1, returns: Int = 0, phase: String = "rang", items: List<WidgetItem> = emptyList(), id: String = id()) =
    WidgetReminder(id, text, ringAt, phase, urgent, 1, generation, ringAt, returns, items)
  private fun scheduled(text: String, due: Long, id: String = id()) = WidgetReminder(id, text, due, "scheduled", false, 1, 1, null, 0, emptyList())
  private fun copy(vararg r: WidgetReminder, fetchedAt: Long = at(5, 12), notice: WidgetNotice? = null, rang: Map<String, Long> = emptyMap()) =
    WidgetCopy(node, fetchedAt, r.toList(), notice, rang.ifEmpty { r.filter { it.phase == "rang" || it.phase == "failed" }.associate { it.id to it.triggeredAt!! } })
  private fun screen(now: Long, c: WidgetCopy?, pending: Set<String> = emptySet(), z: ZoneId = zone) = NodeWidgetState.compute(now, z, c, pending, true)
  private fun notice(at: Long, title: String = "A RTX 5080 caiu", body: String = "Em estoque, à vista no PIX", messageId: String = "m1") = WidgetNotice("c1", messageId, title, body, at)

  @Test fun anUrgentReminderThatRangBeatsEverythingAndOffersFeitoAndPlus10() {
    val beer = rang("Tira a cerveja do freezer", at(5, 12), urgent = true)
    val s = screen(at(5, 12, 5), copy(beer, scheduled("Dentista", at(5, 15)), notice = notice(at(5, 12, 1))))
    assertEquals("Agora", s.label); assertEquals(WidgetTone.GOLD, s.tone); assertEquals("Tira a cerveja do freezer", s.title)
    assertEquals(WidgetAnswer(beer.id, 1, 1), s.answer); assertTrue(s.snooze); assertEquals(2, s.more); assertEquals(WidgetTap.Reminder(beer.id), s.tap)
    assertNull(s.footer)
  }

  @Test fun theUrgentBandEndsExactlyThreeHoursAfterTheFirstRingAndTheReminderLeavesAfterTwelve() {
    val r = rang("Urgente", at(5, 9), urgent = true); val other = scheduled("Outro", at(5, 20))
    assertEquals("Agora", screen(at(5, 12) - minute, copy(r, other)).label)
    assertEquals("Lembrete", screen(at(5, 12), copy(r, other)).label)
    assertEquals("Lembrete", screen(at(5, 21) - minute, copy(r, other)).label)
    assertEquals("Outro", screen(at(5, 21), copy(r, other)).title)
  }

  @Test fun anInsistingUrgentReminderSaysSinceWhenAndAnItemListSaysWhatIsMissing() {
    val insisting = rang("Cerveja", at(5, 12), urgent = true, returns = 2)
    assertEquals("Insistindo desde 12:00", screen(at(5, 12, 1), copy(insisting)).detail)
    val items = rang("Casa", at(5, 12), items = listOf(WidgetItem("lavar", true), WidgetItem("estender as roupas", false), WidgetItem("dar uma geral", false)))
    assertEquals("estender as roupas, dar uma geral", screen(at(5, 12, 1), copy(items)).detail)
    assertEquals("tocou às 12:00", screen(at(5, 12, 1), copy(rang("Boleto", at(5, 12)))).detail)
  }

  @Test fun anOrdinaryReminderAndOneThatNeverArrivedHaveTheirOwnLabels() {
    assertEquals("Lembrete", screen(at(5, 12, 1), copy(rang("Boleto", at(5, 12)))).label)
    val failed = screen(at(5, 12, 1), copy(rang("Boleto", at(5, 9), phase = "failed")))
    assertEquals("Não chegou", failed.label); assertEquals("era às 09:00", failed.detail); assertNotNull(failed.answer); assertFalse(failed.snooze)
  }

  @Test fun anUnreadNoticeShowsItsTitleAndOpensTheConversationAndLeavesAfterSixHours() {
    val c = copy(notice = notice(at(5, 12, 4)), fetchedAt = at(5, 12, 5))
    val s = screen(at(5, 12, 10), c)
    assertEquals("Aviso · 12:04", s.label); assertEquals("A RTX 5080 caiu", s.title); assertEquals("Em estoque, à vista no PIX", s.detail)
    assertEquals(WidgetTap.Conversation("c1", "m1"), s.tap); assertEquals("Toque para abrir a conversa", s.hint); assertNull(s.answer)
    assertEquals("Aviso · 12:04", screen(at(5, 18, 4) - minute, c.copy(fetchedAt = at(5, 18))).label)
    assertTrue(screen(at(5, 18, 4), c.copy(fetchedAt = at(5, 18))).isLine)
  }

  @Test fun aNoticeWithoutAHeadlineOfItsOwnUsesTheFirstSentenceOfItsBody() {
    val s = screen(at(5, 12, 10), copy(notice = notice(at(5, 12, 4), title = "Aegis", body = "O PIX caiu. Confira o extrato."), fetchedAt = at(5, 12, 5)))
    assertEquals("O PIX caiu.", s.title); assertEquals("Confira o extrato.", s.detail)
  }

  @Test fun aNoticeHeOpenedIsGone() {
    val c = copy(notice = notice(at(5, 12, 4)), fetchedAt = at(5, 12, 5)).copy(seenNotices = setOf("m1"))
    assertTrue(screen(at(5, 12, 10), c).isLine)
  }

  @Test fun aNoticeFromAPushWithNoMessageIdIsGoneOnceItsConversationWasOpened() {
    val n = notice(at(5, 12, 4)).copy(messageId = null)
    val c = copy(notice = n, fetchedAt = at(5, 12, 5))
    assertEquals("Aviso · 12:04", screen(at(5, 12, 10), c).label)
    assertTrue(screen(at(5, 12, 10), c.copy(seenNotices = setOf(n.conversationId))).isLine)
  }

  @Test fun aNoticeBeatsTheNextThingAndItComesBeforeAnOrdinaryReminderOnlyWhenMoreRecent() {
    val r = rang("Boleto", at(5, 9))
    assertEquals("Aviso · 12:04", screen(at(5, 12, 10), copy(r, notice = notice(at(5, 12, 4)), fetchedAt = at(5, 12, 5))).label)
    assertEquals("Lembrete", screen(at(5, 12, 10), copy(r, notice = notice(at(5, 8, 4)), fetchedAt = at(5, 12, 5))).label)
  }

  @Test fun theNextThingEntersExactly24HoursAheadAndShowsTodayOrTomorrow() {
    val dentist = scheduled("Dentista", at(6, 15, 30))
    assertTrue(screen(at(5, 15, 30) - minute, copy(dentist, fetchedAt = at(5, 15))).isLine)
    val entered = screen(at(5, 15, 30), copy(dentist, fetchedAt = at(5, 15)))
    assertEquals("Amanhã", entered.label); assertEquals("Amanhã às 15:30", entered.detail)
    val today = screen(at(6, 9), copy(dentist, fetchedAt = at(6, 8)))
    assertEquals("Hoje", today.label); assertEquals("Hoje às 15:30", today.detail); assertNull(today.answer)
  }

  @Test fun theSecondThingGoesInTheFooterWithDepoisOrTomorrow() {
    val kali = scheduled("Água da Kali", at(5, 20)); val passage = scheduled("Comprar a passagem", at(6, 10)); val dentist = scheduled("Dentista", at(5, 15))
    val s = screen(at(5, 14), copy(dentist, kali, passage, fetchedAt = at(5, 13, 30)))
    assertEquals("Dentista", s.title); assertEquals(WidgetFooter("Depois: ", "20:00", " Água da Kali"), s.footer); assertEquals(2, s.more)
    val t = screen(at(5, 19), copy(kali, passage, fetchedAt = at(5, 18, 30)))
    assertEquals(WidgetFooter("Amanhã, ", "10:00", ": Comprar a passagem"), t.footer)
  }

  @Test fun tiesAreBrokenByTheFirstRingThenTheMostRecentThenTheIdentifier() {
    val a = rang("A", at(5, 10), urgent = true, id = "00000000-0000-0000-0000-00000000000a"); val b = rang("B", at(5, 9), urgent = true, id = "00000000-0000-0000-0000-00000000000b")
    assertEquals("B", screen(at(5, 10, 5), copy(a, b, fetchedAt = at(5, 10, 1))).title)
    val c = rang("C", at(5, 10)); val d = rang("D", at(5, 11))
    assertEquals("D", screen(at(5, 11, 5), copy(c, d, fetchedAt = at(5, 11, 1))).title)
    val e = rang("E", at(5, 10), id = "00000000-0000-0000-0000-00000000000e"); val f = rang("F", at(5, 10), id = "00000000-0000-0000-0000-00000000000f")
    assertEquals("E", screen(at(5, 10, 5), copy(f, e, fetchedAt = at(5, 10, 1))).title)
  }

  @Test fun thePlusCountsTheOthersCapsAtNineAndLeavesUntimedTasksOut() {
    val many = (1..12).map { rang("R$it", at(5, 10) + it * minute) }
    val untimed = WidgetReminder(id(), "Sem hora", null, "untimed", false, 1, 1, null, 0, emptyList())
    assertEquals(9, screen(at(5, 11), copy(*many.toTypedArray(), untimed, fetchedAt = at(5, 10, 30))).more)
    val two = screen(at(5, 11), copy(many[0], many[1], many[2], untimed, fetchedAt = at(5, 10, 30)))
    assertEquals(2, two.more); assertEquals(2, two.now.size); assertEquals(listOf("Sem hora"), two.untimed.map { it.title })
  }

  @Test fun theWindowListsExactlyTheOthersGroupedAndEachRowKeepsItsAction() {
    val rang = rang("Boleto", at(5, 12), urgent = true); val soon = scheduled("Dentista", at(5, 15)); val seen = WidgetReminder(id(), "Vista", null, "seen", false, 1, 1, null, 0, emptyList())
    val s = screen(at(5, 12, 5), copy(rang, soon, seen, notice = notice(at(5, 12, 2)), fetchedAt = at(5, 12, 3)))
    assertEquals(2, s.more); assertEquals(1, s.now.size); assertEquals("A RTX 5080 caiu", s.now[0].title); assertEquals(1, s.soon.size); assertEquals("Dentista", s.soon[0].title)
    assertEquals("Vista", s.untimed.single().title); assertNotNull(s.untimed.single().answer)
    assertEquals(s.more, s.now.size + s.soon.size)
  }

  @Test fun anAnsweredOrPendingReminderDisappearsAndTheNextOneShowsAtOnce() {
    val beer = rang("Cerveja", at(5, 12), urgent = true); val bus = scheduled("Ônibus", at(5, 14, 30))
    val c = copy(beer, bus, fetchedAt = at(5, 12, 1))
    assertEquals("Ônibus", screen(at(5, 12, 2), c, pending = setOf(beer.id)).title)
    assertEquals("Ônibus", screen(at(5, 12, 2), c.copy(answered = mapOf(beer.id to WidgetAnswered(1, at(5, 12, 2))))).title)
    assertEquals("Cerveja", screen(at(5, 12, 2), c.copy(answered = mapOf(beer.id to WidgetAnswered(0, at(5, 12, 2))))).title)
  }

  @Test fun theDayOfTheDesignFromEightToFifteenOhTwo() {
    val beer = rang("Tira a cerveja", at(5, 12, 35), urgent = true); val bus = scheduled("Ônibus às 14:30", at(5, 14, 30)); val evening = scheduled("Lembrete das 18h", at(5, 18))
    val n1 = notice(at(5, 11, 20))
    assertEquals("Ônibus às 14:30", screen(at(5, 8), copy(bus, evening, fetchedAt = at(5, 8))).title)
    assertEquals(1, screen(at(5, 8), copy(bus, evening, fetchedAt = at(5, 8))).more)
    assertEquals(2, screen(at(5, 11, 30), copy(bus, evening, notice = n1, fetchedAt = at(5, 11, 25))).more)
    assertEquals("Aviso · 11:20", screen(at(5, 11, 30), copy(bus, evening, notice = n1, fetchedAt = at(5, 11, 25))).label)
    val ring = screen(at(5, 12, 36), copy(beer, bus, evening, notice = n1, fetchedAt = at(5, 12, 35)))
    assertEquals("Agora", ring.label); assertEquals(3, ring.more)
    // Feito on the beer: the next thing shows at once. Without trips (W1b) the unread notice is the next thing; with it gone, the bus.
    assertEquals("A RTX 5080 caiu", screen(at(5, 12, 37), copy(bus, evening, notice = n1, fetchedAt = at(5, 12, 36)), pending = setOf(beer.id)).title)
    assertEquals("Ônibus às 14:30", screen(at(5, 12, 37), copy(bus, evening, fetchedAt = at(5, 12, 36))).title)
  }

  @Test fun theCopyAgeDecidesWhatIsSaidAboutIt() {
    val r = rang("Boleto", at(5, 9)); val n = notice(at(5, 8, 30))
    val c = copy(r, notice = n, fetchedAt = at(5, 9, 1))
    assertNull(screen(at(5, 11, 1), c).stale); assertNull(screen(at(5, 11, 1), c).footer)
    assertEquals("atualizado às 09:01", screen(at(5, 11, 2), c).stale)
    val day = screen(at(6, 9, 2), c.copy(reminders = listOf(r.copy(phase = "scheduled", dueAt = at(6, 10)))))
    assertEquals("sem conexão desde ontem, 09:01", day.stale); assertEquals("Boleto", day.title)
    assertTrue(screen(at(6, 9, 2), c.copy(reminders = emptyList())).title.startsWith("Sem conexão."))
    val old = screen(at(8, 9, 2), c)
    assertEquals("Sem conexão desde terça. Toque para abrir.", old.title)
  }

  @Test fun aStaleCopyWithNothingToShowNeverShowsHerLine() {
    val s = screen(at(5, 14, 11), copy(fetchedAt = at(5, 12)))
    assertFalse(s.isLine); assertEquals("Sem conexão. O que eu sei é das 12:00.", s.title)
    assertTrue(screen(at(5, 13, 59), copy(fetchedAt = at(5, 12))).isLine)
  }

  @Test fun aScheduledReminderPastItsTimeInAnOldCopySaysOnlyWhenItWas() {
    val s = screen(at(5, 9, 30), copy(scheduled("Boleto", at(5, 9)), fetchedAt = at(5, 7)))
    assertEquals("era às 09:00", s.detail); assertEquals("Lembrete", s.label)
  }

  @Test fun notSignedInOrNoCopyYetHasItsOwnMessages() {
    assertEquals("Abra a Aegis para entrar", NodeWidgetState.compute(at(5, 9), zone, null, emptySet(), false).title)
    assertEquals("Atualizando…", NodeWidgetState.compute(at(5, 9), zone, null, emptySet(), true).title)
  }

  @Test fun theNextChangeIsAlwaysInTheFutureAndLandsOnTheExactEdge() {
    val r = rang("Urgente", at(5, 9), urgent = true); val later = scheduled("Depois", at(6, 10))
    val c = copy(r, later, fetchedAt = at(5, 9, 1))
    for (step in 0 until 40 * 60 step 13) {
      val now = at(5, 9, 2) + step * minute
      assertTrue("at +$step", screen(now, c).nextChangeAt > now)
    }
    assertEquals(at(6, 10) - 24 * hour, screen(at(5, 9, 2), c).nextChangeAt)
    assertEquals(at(5, 9, 1) + 2 * hour, screen(at(5, 10, 2), c).nextChangeAt)
    val line = screen(at(5, 9, 30), copy(fetchedAt = at(5, 9)))
    assertEquals(at(5, 11), line.nextChangeAt)
    assertTrue(screen(at(5, 9, 30), copy(fetchedAt = at(5, 9))).isLine)
  }

  @Test fun aLineOnlyChangesWhenTheListOfThingsDoes() {
    val s = screen(at(5, 9), copy(fetchedAt = at(5, 9)))
    assertTrue(s.isLine); assertEquals(NodeWidgetLines.at(at(5, 9), zone), s.title)
    assertEquals(s.key, screen(at(5, 9, 40), copy(fetchedAt = at(5, 9, 30))).key)
  }

  @Test fun theHourOfTheDayAndTheSubtitleFollowThePhonesZone() {
    val dentist = scheduled("Dentista", ZonedDateTime.of(2027, 1, 6, 1, 30, 0, 0, ZoneId.of("UTC")).toInstant().toEpochMilli())
    val now = ZonedDateTime.of(2027, 1, 5, 23, 0, 0, 0, ZoneId.of("UTC")).toInstant().toEpochMilli()
    val c = copy(dentist, fetchedAt = now)
    assertEquals("Hoje às 22:30", screen(now, c, z = ZoneId.of("America/Sao_Paulo")).detail)
    assertEquals("Amanhã às 01:30", screen(now, c, z = ZoneId.of("UTC")).detail)
  }

  @Test fun aNewSourceJoinsTheListWithoutChangingTheCompute() {
    assertEquals(listOf(WidgetTripSource, WidgetEventSource, WidgetShoppingSource, WidgetReminderSource, WidgetNoticeSource), NodeWidgetState.sources)
  }
}
