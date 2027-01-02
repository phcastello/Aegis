package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.ZoneId
import java.time.ZonedDateTime

/** W2: the shopping list on the widget, at the market and offline. Items and places are invented. */
class NodeWidgetShoppingTest {
  private val zone = ZoneId.of("America/Sao_Paulo")
  private val node = "n"
  private val listId = "00000000-0000-0000-0000-0000000000aa"
  private fun at(hour: Int, minute: Int = 0) = ZonedDateTime.of(2027, 1, 5, hour, minute, 0, 0, zone).toInstant().toEpochMilli()
  private val minute = 60_000L
  private fun item(text: String, done: Boolean = false) = WidgetItem(text, done)
  private val milk = item("2 leites"); private val cat = item("Sachê das gatas"); private val coffee = item("Café"); private val eggs = item("Ovos", true)
  private fun copy(shopping: WidgetShopping? = WidgetShopping(listId, listOf(milk, cat, coffee, eggs)), reminders: List<WidgetReminder> = emptyList(), events: List<WidgetEvent> = emptyList(), fetchedAt: Long = at(11)) =
    WidgetCopy(node, fetchedAt, reminders, null, reminders.filter { it.phase == "rang" }.associate { it.id to it.triggeredAt!! }, events = events, shopping = shopping)
  private fun screen(now: Long, c: WidgetCopy, marketUntil: Long = now + 60 * minute, queue: List<WidgetShopTap> = emptyList()) =
    NodeWidgetState.compute(now, zone, c, emptySet(), true, marketUntil, queue)
  private fun tap(text: String, done: Boolean, n: Int = 1) = WidgetShopTap("t$n", text, done, at(12))

  // The approved sketch: "COMPRAS · FALTAM 4", open boxes first, ticked ones struck at the end; the strip says "Faltam 4 itens".
  @Test fun atTheMarketTheListTakesTheScreenWithUntickedFirstAndTickedLast() {
    val s = screen(at(12), copy())
    assertEquals("Compras · faltam 3", s.label); assertEquals(WidgetTone.GREEN, s.tone)
    assertEquals("Faltam 3 itens", s.title); assertEquals("2 leites, Sachê das gatas, Café", s.detail)
    assertEquals(listOf(milk, cat, coffee, eggs), s.shop)
    assertEquals(WidgetTap.Reminder(listId), s.tap); assertNull(s.answer)
  }

  @Test fun outsideAMarketItIsNotShownAndTheRestOfTheWidgetIsAsBefore() {
    val c = copy()
    assertTrue(screen(at(12), c, marketUntil = 0).isLine)
    assertTrue("evidence that ended is no evidence", screen(at(12), c, marketUntil = at(12)).isLine)
  }

  @Test fun awayFromAMarketTheListIsARowOfThePlusWindowWithoutFeito() {
    val away = screen(at(12), copy(), marketUntil = 0).untimed
    assertEquals(listOf(WidgetRow("Lista de compras", "2 leites, Sachê das gatas, Café", null, WidgetTap.Reminder(listId))), away)
    assertTrue("at the market it is the screen, not a row", screen(at(12), copy()).untimed.isEmpty())
    assertTrue(screen(at(12), copy(WidgetShopping(listId, listOf(item("Ovos", true)))), marketUntil = 0).untimed.isEmpty())
    assertEquals("a tick not yet sent leaves the row", "Sachê das gatas, Café", screen(at(12), copy(), marketUntil = 0, queue = listOf(tap("2 leites", true))).untimed.single().detail)
  }

  @Test fun aListWithNothingLeftOrNoListShowsNothing() {
    assertTrue(screen(at(12), copy(WidgetShopping(listId, listOf(item("Ovos", true))))).isLine)
    assertTrue(screen(at(12), copy(WidgetShopping(listId, emptyList()))).isLine)
    assertTrue(screen(at(12), copy(null)).isLine)
  }

  @Test fun oneItemLeftSaysItInTheSingular() {
    val s = screen(at(12), copy(WidgetShopping(listId, listOf(item("Pão"), item("Ovos", true)))))
    assertEquals("Falta 1 item", s.title); assertEquals("Compras · faltam 1", s.label)
  }

  @Test fun whenTheListIsTheMainThingItsTicksComeFromTheQueueByExactTextAndTheItemGoesLast() {
    val s = screen(at(12), copy(), queue = listOf(tap("Café", true)))
    assertEquals(listOf(milk, cat, item("Café", true), eggs), s.shop)
    assertEquals("Faltam 2 itens", s.title)
  }

  @Test fun aTickOnAnotherTextNeverTouchesTheItemItSoundsLike() {
    // "leite" is not "2 leites": only the full text ticks an item, so an offline tick can never hit the wrong line.
    val s = screen(at(12), copy(), queue = listOf(tap("leite", true), tap("2 leites ", true, 2), tap("CAFÉ", true, 3)))
    assertEquals(listOf(milk, cat, coffee, eggs), s.shop)
  }

  @Test fun untickingBringsTheItemBackAmongTheOpenOnes() {
    val s = screen(at(12), copy(), queue = listOf(tap("Ovos", false)))
    assertEquals(listOf(milk, cat, coffee, item("Ovos")), s.shop); assertEquals("Faltam 4 itens", s.title)
  }

  @Test fun tickingTheLastItemLeavesTheListScreen() {
    val c = copy(WidgetShopping(listId, listOf(item("Pão"))))
    assertEquals("Falta 1 item", screen(at(12), c).title)
    assertTrue(screen(at(12), c, queue = listOf(tap("Pão", true))).isLine)
  }

  @Test fun anUrgentReminderAndAnAppointmentWithinTheHourComeBeforeTheListButOrdinaryThingsDoNot() {
    val urgent = WidgetReminder("00000000-0000-0000-0000-000000000001", "Tira a cerveja", at(11), "rang", true, 1, 1, at(11), 0, emptyList())
    val plain = WidgetReminder("00000000-0000-0000-0000-000000000002", "Regar", at(11), "rang", false, 1, 1, at(11), 0, emptyList())
    assertEquals("Agora", screen(at(12), copy(reminders = listOf(urgent))).label)
    assertEquals("Compras · faltam 3", screen(at(12), copy(reminders = listOf(plain))).label)
    val dentist = WidgetEvent("e", "Dentista", at(12, 40), null, null, false)
    val s = screen(at(12), copy(events = listOf(dentist)))
    assertEquals("Dentista", s.title)
    assertEquals("the list stays one tap away", 1, s.more)
  }

  @Test fun theWindowOfBeingInsideEndsOnItsOwnAndTheAlarmKnowsWhen() {
    val s = screen(at(12), copy(), marketUntil = at(12, 30))
    assertEquals(at(12, 30), s.nextChangeAt)
    assertTrue(screen(at(12, 30), copy(), marketUntil = at(12, 30)).isLine)
  }

  // --- the places ---
  private fun manifest(node: String = "n", lease: String = "2027-01-12T12:00:00Z", places: List<Triple<String, String, List<String>>>) =
    JSONObject().put("observerNodeId", node).put("leaseUntil", lease).put("places", JSONArray(places.map { (id, name, aliases) ->
      JSONObject().put("id", id).put("name", name).put("type", "other").put("aliases", JSONArray(aliases)) }))
  private fun state(confirmed: String, capturedAt: Long) = JSONObject().put("confirmed", confirmed).put("candidate", "unknown").put("candidateAt", 0).put("lastCapturedAt", capturedAt)
  private val now = at(12)

  @Test fun aPlaceIsAMarketByTheWordsInItsNameOrItsAliasesWithoutCaseOrAccents() {
    assertTrue(WidgetMarket.isMarket("Supermercado Bom Preço", emptyList()))
    assertTrue(WidgetMarket.isMarket("MERCADO da esquina", emptyList()))
    assertTrue(WidgetMarket.isMarket("Extra", listOf("o atacadão")))
    assertTrue(WidgetMarket.isMarket("Sacolão", emptyList()))
    assertFalse(WidgetMarket.isMarket("Casa da Kali", listOf("apê")))
    assertFalse("a word inside another word is not a market", WidgetMarket.isMarket("Mercadológico Ltda", emptyList()))
    assertFalse(WidgetMarket.isMarket("Farmácia", listOf("remédios")))
  }

  @Test fun insideAMarketPlaceTheWindowIsTheNewestEvidencePlusThreeHours() {
    val m = manifest(places = listOf(Triple("p1", "Casa", emptyList()), Triple("p2", "Mercado Central", emptyList())))
    val states = mapOf("p1" to state("inside", now - minute), "p2" to state("inside", now - 20 * minute))
    assertEquals(now - 20 * minute + WidgetMarket.WINDOW_MS, WidgetMarket.until(m, node, now) { states[it] })
  }

  @Test fun insideANonMarketOutsideOrUnknownOrTooOldIsNotAtTheMarket() {
    val m = manifest(places = listOf(Triple("p1", "Casa", emptyList()), Triple("p2", "Mercado Central", emptyList())))
    fun until(s: Map<String, JSONObject>) = WidgetMarket.until(m, node, now) { s[it] }
    assertEquals("inside a house only", 0L, until(mapOf("p1" to state("inside", now))))
    assertEquals(0L, until(mapOf("p2" to state("outside", now))))
    assertEquals(0L, until(mapOf("p2" to state("unknown", now))))
    assertEquals("no state saved yet", 0L, until(emptyMap()))
    assertEquals("a missed exit cannot keep the list up all day", 0L, until(mapOf("p2" to state("inside", now - WidgetMarket.WINDOW_MS - minute))))
    assertEquals("evidence with no time", 0L, until(mapOf("p2" to state("inside", 0))))
  }

  @Test fun aManifestOfAnotherPhoneOrAnExpiredOneIsNotBelieved() {
    val inside = { _: String -> state("inside", now) }
    val places = listOf(Triple("p2", "Mercado Central", emptyList<String>()))
    assertTrue(WidgetMarket.until(manifest(places = places), node, now, inside) > 0)
    assertEquals(0L, WidgetMarket.until(manifest(node = "other", places = places), node, now, inside))
    assertEquals(0L, WidgetMarket.until(manifest(lease = "2027-01-05T11:00:00Z", places = places), node, now, inside))
    assertEquals(0L, WidgetMarket.until(null, node, now, inside))
    assertEquals(0L, WidgetMarket.until(manifest(places = places), null, now, inside))
  }

  // --- the queue ---
  @Test fun theQueueKeepsOneEntryPerExactTextTheLastTapInTheOrderTheyWereMade() {
    var q = emptyList<WidgetShopTap>()
    q = WidgetShopQueue.add(q, tap("Café", true, 1)); q = WidgetShopQueue.add(q, tap("Leite", true, 2)); q = WidgetShopQueue.add(q, tap("Café", false, 3))
    assertEquals(listOf("Leite" to true, "Café" to false), q.map { it.text to it.done })
    assertEquals(listOf("t3"), WidgetShopQueue.remove(q, "t2").map { it.id })
  }

  @Test fun theQueueSurvivesARestartAndIsNotReadByAnotherPhoneIdentity() {
    val q = listOf(tap("Café", true, 1), tap("Sachê das gatas", false, 2))
    val json = JSONObject(WidgetShopQueue.toJson(node, q).toString())
    assertEquals(q, WidgetShopQueue.fromJson(json, node))
    assertEquals(emptyList<WidgetShopTap>(), WidgetShopQueue.fromJson(json, "other"))
    assertEquals(emptyList<WidgetShopTap>(), WidgetShopQueue.fromJson(json, null))
  }

  @Test fun onlyATextTheServerWouldAcceptEntersTheQueue() {
    assertTrue(WidgetShopQueue.valid("2 leites")); assertTrue(WidgetShopQueue.valid("a".repeat(80)))
    assertFalse(WidgetShopQueue.valid("")); assertFalse(WidgetShopQueue.valid("   ")); assertFalse(WidgetShopQueue.valid("a".repeat(81))); assertFalse(WidgetShopQueue.valid("leite\ncafé"))
  }

  @Test fun aRefusedTickIsDroppedButALostNetworkALoginOrABusyServerKeepsIt() {
    assertEquals(WidgetShopQueue.Fate.DROP, WidgetShopQueue.fate(400)); assertEquals(WidgetShopQueue.Fate.DROP, WidgetShopQueue.fate(404)); assertEquals(WidgetShopQueue.Fate.DROP, WidgetShopQueue.fate(422))
    assertEquals(WidgetShopQueue.Fate.WAIT, WidgetShopQueue.fate(401))
    for (status in listOf(408, 429, 500, 502, 503)) assertEquals(status.toString(), WidgetShopQueue.Fate.RETRY, WidgetShopQueue.fate(status))
  }

  // --- the copy ---
  @Test fun theServersListIsReadByFullTextAndNullMeansThereIsNoList() {
    fun answer(shopping: Any) = JSONObject().put("reminders", JSONArray()).put("notice", JSONObject.NULL).put("shopping", shopping).put("trips", JSONArray()).put("events", JSONArray())
    val list = JSONObject().put("id", listId).put("items", JSONArray().put(JSONObject().put("text", "2 leites").put("done", false)).put(JSONObject().put("text", "Ovos").put("done", true)))
    val first = NodeWidgetCopyRules.parse(node, answer(list), at(12), null)
    assertEquals(WidgetShopping(listId, listOf(item("2 leites"), item("Ovos", true))), first.shopping)
    // The list is the server's own: a later answer with none takes it away, unlike the calendar it does not keep the old one.
    assertNull(NodeWidgetCopyRules.parse(node, answer(JSONObject.NULL), at(13), first).shopping)
  }

  @Test fun theListIsKeptInTheOfflineFileAndOldFilesReadAsNoList() {
    val c = copy()
    assertEquals(c.shopping, NodeWidgetCopyRules.fromJson(JSONObject(NodeWidgetCopyRules.toJson(c).toString())).shopping)
    assertNull(NodeWidgetCopyRules.fromJson(JSONObject(NodeWidgetCopyRules.toJson(copy(null)).toString())).shopping)
    assertNull(NodeWidgetCopyRules.fromJson(JSONObject(NodeWidgetCopyRules.toJson(c).toString()).apply { remove("shopping") }).shopping)
  }

  @Test fun theRoutesAnswerAfterATickIsReadAsTheNewList() {
    val reminder = JSONArray().put(JSONObject().put("number", 1).put("text", "Café").put("done", true))
    assertEquals(WidgetShopping(listId, listOf(item("Café", true))), NodeWidgetCopyRules.shoppingOf(listId, reminder))
  }
}
