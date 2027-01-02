package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

class NodeWidgetCopyTest {
  private val node = "11111111-1111-1111-1111-111111111111"
  private val id = "22222222-2222-2222-2222-222222222222"
  private val t0 = Instant.parse("2027-01-05T15:00:00Z").toEpochMilli()

  private fun reminder(id: String = this.id, phase: String = "rang", triggeredAt: String? = "2027-01-05T14:00:00Z", generation: Int = 1, text: String = "Tira a cerveja") = JSONObject()
    .put("reminderId", id).put("text", text).put("dueAt", "2027-01-05T14:00:00Z").put("phase", phase).put("urgent", true).put("revision", 1).put("generation", generation)
    .put("triggeredAt", triggeredAt ?: JSONObject.NULL).put("returns", 0).put("items", JSONArray())
  private fun response(vararg r: JSONObject, notice: JSONObject? = null) = JSONObject().put("reminders", JSONArray(r.toList())).put("notice", notice ?: JSONObject.NULL)
    .put("shopping", JSONObject.NULL).put("trips", JSONArray()).put("events", JSONArray())

  @Test fun theRouteAnswerBecomesACopyAndItRoundTripsThroughItsFile() {
    val notice = JSONObject().put("conversationId", "33333333-3333-3333-3333-333333333333").put("messageId", "44444444-4444-4444-4444-444444444444").put("title", "T").put("body", "B").put("at", "2027-01-05T14:30:00Z")
    val copy = NodeWidgetCopyRules.merge(null, node, response(reminder(), notice = notice), t0, t0 + 1000).first!!
    assertEquals(1, copy.reminders.size); assertEquals("rang", copy.reminders[0].phase); assertEquals("T", copy.notice!!.title)
    assertEquals(copy, NodeWidgetCopyRules.fromJson(JSONObject(NodeWidgetCopyRules.toJson(copy).toString())))
  }

  @Test fun aBrokenAnswerIsRefusedWholeAndTheOldCopyStays() {
    val bad = response(reminder().put("reminderId", "not-a-uuid"))
    val failed = runCatching { NodeWidgetCopyRules.merge(null, node, bad, t0, t0) }
    assertTrue(failed.isFailure)
  }

  @Test fun aFetchThatStartedBeforeANotificationIsDroppedAndAskedAgainOnce() {
    val old = NodeWidgetCopyRules.notified(null, node, id, "Lembrete: Tira a cerveja", 1, 1, t0 + 500)
    val (copy, again) = NodeWidgetCopyRules.merge(old, node, response(), startedAt = t0, now = t0 + 2000)
    assertTrue(again); assertEquals(old, copy)
    val (fresh, stale) = NodeWidgetCopyRules.merge(old, node, response(reminder()), startedAt = t0 + 600, now = t0 + 2000)
    assertFalse(stale); assertEquals("Tira a cerveja", fresh!!.reminders.single().text)
  }

  @Test fun aNotificationShowsAtOnceAsRangWithoutTheAnnouncementPrefix() {
    val copy = NodeWidgetCopyRules.notified(null, node, id, "Lembrete: Tira a cerveja", 2, 3, t0)
    val r = copy.reminders.single()
    assertEquals("Tira a cerveja", r.text); assertEquals("rang", r.phase); assertEquals(3L, r.generation); assertEquals(t0, copy.firstRang[id])
  }

  @Test fun theFirstRingIsKeptWhenTheServerChangesTheTimeOnAReturn() {
    val first = NodeWidgetCopyRules.merge(null, node, response(reminder(triggeredAt = "2027-01-05T14:00:00Z")), t0, t0).first!!
    val again = NodeWidgetCopyRules.merge(first, node, response(reminder(triggeredAt = "2027-01-05T14:45:00Z")), t0 + 1, t0 + 1).first!!
    assertEquals(Instant.parse("2027-01-05T14:00:00Z").toEpochMilli(), again.firstRang[id])
  }

  @Test fun anAnsweredReminderStaysHiddenUntilAFetchThatStartedAfterTheAnswer() {
    val copy = NodeWidgetCopyRules.merge(null, node, response(reminder()), t0, t0).first!!
    val answered = NodeWidgetCopyRules.answered(copy, id, 1, t0 + 100)!!
    val ctx = { c: WidgetCopy -> WidgetContext(t0 + 200, java.time.ZoneId.of("UTC"), c, emptySet()) }
    assertTrue(ctx(answered).hidden(id, 1))
    val early = NodeWidgetCopyRules.merge(answered, node, response(reminder()), t0 + 50, t0 + 300)
    assertTrue(early.second)
    val late = NodeWidgetCopyRules.merge(answered, node, response(reminder()), t0 + 150, t0 + 300).first!!
    assertFalse(ctx(late).hidden(id, 1))
  }

  @Test fun aLaterRingOfTheSameReminderAfterASnoozeIsNotHidden() {
    val answered = NodeWidgetCopyRules.answered(NodeWidgetCopyRules.notified(null, node, id, "x", 1, 1, t0), id, 1, t0 + 1)!!
    val rang = NodeWidgetCopyRules.notified(answered, node, id, "x", 2, 2, t0 + 5000)
    assertFalse(WidgetContext(t0 + 6000, java.time.ZoneId.of("UTC"), rang, emptySet()).hidden(id, 2))
  }

  @Test fun aWithdrawalOfAnOlderGenerationLeavesTheNewerOne() {
    val copy = NodeWidgetCopyRules.notified(null, node, id, "x", 1, 3, t0)
    assertEquals(1, NodeWidgetCopyRules.withdrawn(copy, id, 2, t0 + 1)!!.reminders.size)
    assertEquals(0, NodeWidgetCopyRules.withdrawn(copy, id, 3, t0 + 1)!!.reminders.size)
  }

  @Test fun anotherNodeNeverSeesTheCopy() {
    val copy = NodeWidgetCopyRules.merge(null, node, response(reminder()), t0, t0).first!!
    val other = NodeWidgetCopyRules.merge(copy, "99999999-9999-9999-9999-999999999999", response(), t0 + 1, t0 + 1).first!!
    assertEquals(0, other.reminders.size); assertNull(other.notice)
  }

  @Test fun aNoticeTheOwnerOpenedIsRememberedOnlyWhileItIsTheCurrentOne() {
    val notice = JSONObject().put("conversationId", "33333333-3333-3333-3333-333333333333").put("messageId", "44444444-4444-4444-4444-444444444444").put("title", "T").put("body", "B").put("at", "2027-01-05T14:30:00Z")
    val copy = NodeWidgetCopyRules.merge(null, node, response(notice = notice), t0, t0).first!!
    val seen = NodeWidgetCopyRules.noticeSeen(copy, "44444444-4444-4444-4444-444444444444", t0 + 1)!!
    assertEquals(setOf("44444444-4444-4444-4444-444444444444"), seen.seenNotices)
    assertTrue(NodeWidgetCopyRules.merge(seen, node, response(), t0 + 2, t0 + 3).first!!.seenNotices.isEmpty())
  }
}
