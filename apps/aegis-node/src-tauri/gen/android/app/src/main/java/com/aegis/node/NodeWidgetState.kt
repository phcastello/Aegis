package com.aegis.node

import java.time.DayOfWeek
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.TextStyle
import java.util.Locale

/** What the widget may show, from one copy of the server's answer. Pure: no Android, no clock of its own. The rules live in docs/v0.11.0/widget.md. */
internal data class WidgetItem(val text: String, val done: Boolean)
internal data class WidgetReminder(
  val id: String, val text: String, val dueAt: Long?, val phase: String, val urgent: Boolean,
  val revision: Long, val generation: Long, val triggeredAt: Long?, val returns: Int, val items: List<WidgetItem>,
  /** Set when the reminder is a notice a trip made ("Hora de ir..."): it is part of the trip card, never a line of its own. */
  val tripItemId: String? = null, val tripNotice: String? = null,
)
/** A trip item with an hour, as the server sent it. [zone] is the place's own: the hour shown is that place's wall clock. */
internal data class WidgetTrip(val id: String, val kind: String, val title: String, val place: String?, val details: String?, val startsAt: Long, val zone: String, val leadMinutes: Int, val check: String?)
/** A timed appointment that may stand alone. [link] is already checked: https on a google.com host, or null. */
internal data class WidgetEvent(val id: String, val title: String, val start: Long, val location: String?, val link: String?, val fromGmail: Boolean)
internal data class WidgetNotice(val conversationId: String, val messageId: String?, val title: String, val body: String, val at: Long) {
  /** What "he opened it" is remembered by: a push may carry no message id, and then the conversation stands for it. */
  val key: String get() = messageId ?: conversationId
}
/** A Done or snooze that left the widget: hidden until a fetch that started after [at] has run. */
internal data class WidgetAnswered(val generation: Long, val at: Long)
internal data class WidgetCopy(
  val nodeId: String, val fetchedAt: Long, val reminders: List<WidgetReminder>, val notice: WidgetNotice?,
  /** When this phone first saw each reminder ring: the server changes its time on every return. */
  val firstRang: Map<String, Long> = emptyMap(),
  val answered: Map<String, WidgetAnswered> = emptyMap(),
  val seenNotices: Set<String> = emptySet(),
  /** Last change made by a notification or a tap: a fetch that started before it is stale. */
  val localChangeAt: Long = 0,
  val trips: List<WidgetTrip> = emptyList(),
  /** Kept when a fetch could not read the calendar (the server says null): the phone then shows the ones it had. */
  val events: List<WidgetEvent> = emptyList(),
  /** The list as the server kept it at the last fetch; null while there is none. What was ticked since then lives in the queue, not here. */
  val shopping: WidgetShopping? = null,
)

internal enum class WidgetTone { GOLD, ACCENT, GREEN, VIOLET, GRAY }
internal sealed interface WidgetTap {
  object App : WidgetTap
  data class Reminder(val id: String) : WidgetTap
  data class Conversation(val conversationId: String, val messageId: String?) : WidgetTap
  /** The event in the calendar app; the address was checked when the copy was read. */
  data class Link(val url: String) : WidgetTap
}
/** What one tap on "Feito" (or "+10 min") acts on: always the thing that was drawn. */
internal data class WidgetAnswer(val id: String, val revision: Long, val generation: Long)
internal data class WidgetFooter(val prefix: String, val bold: String, val rest: String)
internal data class WidgetRow(val title: String, val detail: String, val answer: WidgetAnswer?, val tap: WidgetTap)

internal data class WidgetCandidate(
  val band: Int, val order: Long, val kind: Int, val id: String, val clock: Long?, val label: String, val tone: WidgetTone,
  val title: String, val detail: String, val hint: String? = null, val answer: WidgetAnswer? = null, val snooze: Boolean = false, val tap: WidgetTap = WidgetTap.App,
  /** A footer of its own ("Sair até as 12:30"), and the short name used when this is the "Depois" of another screen. */
  val footer: WidgetFooter? = null, val short: String? = null,
  /** Same text at the same minute: an appointment and a reminder about it are one thing. */
  val twin: String? = null,
  /** The list drawn as checkboxes (shopping only). */
  val shop: List<WidgetItem> = emptyList(),
)

internal data class WidgetScreen(
  val key: String, val label: String, val tone: WidgetTone, val title: String, val detail: String,
  val hint: String? = null, val footer: WidgetFooter? = null, val stale: String? = null,
  val answer: WidgetAnswer? = null, val snooze: Boolean = false, val more: Int = 0, val tap: WidgetTap = WidgetTap.App,
  val isLine: Boolean = false, val nextChangeAt: Long = 0,
  val now: List<WidgetRow> = emptyList(), val soon: List<WidgetRow> = emptyList(), val untimed: List<WidgetRow> = emptyList(),
  val shop: List<WidgetItem> = emptyList(),
)

/** [marketUntil]: the phone's geofence says he is in a market until then (0: not in one). [shopQueue]: ticks made on the widget that the server has not confirmed. */
internal data class WidgetContext(
  val now: Long, val zone: ZoneId, val copy: WidgetCopy, val pending: Set<String>,
  val marketUntil: Long = 0, val shopQueue: List<WidgetShopTap> = emptyList(),
) {
  val age: Long get() = now - copy.fetchedAt
  fun hidden(id: String, generation: Long): Boolean = id in pending || copy.answered[id]?.let { it.generation >= generation } == true
  fun clock(t: Long): String = NodeWidgetState.hhmm(t, zone)
  fun dayOf(t: Long) = Instant.ofEpochMilli(t).atZone(zone).toLocalDate()
  fun nextMidnight(): Long = dayOf(now).plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
}

/** One source of things to show. Trips, the calendar and shopping join by being added to [NodeWidgetState.sources]; nothing else changes. */
internal interface WidgetSource {
  /** What may be shown now, already in the source's own order key. */
  fun candidates(c: WidgetContext): List<WidgetCandidate>
  /** Every instant after which this source's answer can change, for things not shown yet as well. */
  fun transitions(c: WidgetContext): List<Long>
}

internal object NodeWidgetState {
  const val URGENT_MS = 3 * 3_600_000L
  const val ORDINARY_MS = 12 * 3_600_000L
  const val NOTICE_MS = 6 * 3_600_000L
  const val AHEAD_MS = 24 * 3_600_000L
  const val FRESH_MS = 2 * 3_600_000L
  const val OFFLINE_MS = 24 * 3_600_000L
  const val ONLY_TRIPS_MS = 72 * 3_600_000L
  const val MAX_MORE = 9
  const val MAX_UNTIMED = 10
  private val pt = Locale.forLanguageTag("pt-BR")
  private val hour = DateTimeFormatter.ofPattern("HH:mm")

  fun hhmm(t: Long, zone: ZoneId): String = hour.format(Instant.ofEpochMilli(t).atZone(zone))

  val sources: List<WidgetSource> = listOf(WidgetTripSource, WidgetEventSource, WidgetShoppingSource, WidgetReminderSource, WidgetNoticeSource)

  private fun order(a: WidgetCandidate, b: WidgetCandidate): Int =
    compareValuesBy(a, b, { it.band }, { it.order }, { it.kind }, { it.id })

  fun compute(now: Long, zone: ZoneId, copy: WidgetCopy?, pending: Set<String>, signedIn: Boolean, marketUntil: Long = 0, shopQueue: List<WidgetShopTap> = emptyList()): WidgetScreen {
    if (!signedIn) return message("in", "Abra a Aegis para entrar", "", now, zone, listOf(now + 3_600_000L))
    if (copy == null) return message("load", "Atualizando…", "", now, zone, listOf(now + 60_000L))
    val c = WidgetContext(now, zone, copy, pending, marketUntil, shopQueue)
    val boundaries = listOf(copy.fetchedAt + FRESH_MS, copy.fetchedAt + OFFLINE_MS, copy.fetchedAt + ONLY_TRIPS_MS, c.nextMidnight())
    val transitions = boundaries + sources.flatMap { it.transitions(c) }
    // Past 72 hours only the trip is still worth showing: its hour does not depend on anything that changed since.
    val all = withoutTwins(sources.flatMap { it.candidates(c) }.filter { c.age <= ONLY_TRIPS_MS || it.kind == WidgetTripSource.KIND }
      .filter { !(c.age > OFFLINE_MS && it.band == 5 && it.kind == WidgetNoticeSource.KIND) }).sortedWith(::order)
    if (c.age > ONLY_TRIPS_MS && all.isEmpty())
      return message("old", "Sem conexão desde ${since(c)}. Toque para abrir.", "", now, zone, transitions)
    val untimed = untimedRows(c)
    val main = all.firstOrNull()
    val staleText = when { c.age > OFFLINE_MS -> "sem conexão desde ${since(c)}"; c.age > FRESH_MS -> "atualizado às ${c.clock(copy.fetchedAt)}"; else -> null }
    val others = all.drop(1)
    val rows = { list: List<WidgetCandidate> -> list.map { WidgetRow(it.title, it.detail, it.answer, it.tap) } }
    if (main == null) {
      if (c.age > FRESH_MS) return message("none:${copy.fetchedAt}", "Sem conexão. O que eu sei é das ${c.clock(copy.fetchedAt)}.", "", now, zone, transitions, untimed = untimed)
      val line = NodeWidgetLines.at(now, zone)
      return WidgetScreen("line:$line", "Aegis", WidgetTone.GRAY, line, "", isLine = true, untimed = untimed,
        nextChangeAt = future(now, transitions + NodeWidgetLines.nextChange(now, zone)))
    }
    // "Depois": the next thing with a time of its own (bands 3, 4 and 6), never a notice or a reminder that already rang.
    val next = others.firstOrNull { it.clock != null && it.band in setOf(3, 4, 6) }
    val footer = main.footer ?: if (main.answer != null || main.hint != null || next == null) null else footerOf(c, next)
    return WidgetScreen(
      key = "${main.kind}:${main.id}:${main.answer?.generation}", label = main.label, tone = main.tone, title = main.title, detail = main.detail,
      hint = main.hint, footer = if (staleText != null) null else footer, stale = staleText, answer = main.answer, snooze = main.snooze,
      more = others.size.coerceAtMost(MAX_MORE), tap = main.tap, nextChangeAt = future(now, transitions),
      now = rows(others.filter { it.band <= 5 }), soon = rows(others.filter { it.band == 6 }), untimed = untimed, shop = main.shop,
    )
  }

  private fun footerOf(c: WidgetContext, next: WidgetCandidate): WidgetFooter {
    val tomorrow = c.dayOf(next.clock!!) != c.dayOf(c.now)
    val name = next.short ?: next.title
    return if (tomorrow) WidgetFooter("Amanhã, ", c.clock(next.clock), ": $name") else WidgetFooter("Depois: ", c.clock(next.clock), " $name")
  }

  /** One thing shows once: an appointment and a reminder with the same text at the same minute. The reminder that already rang wins; otherwise the appointment. */
  private fun withoutTwins(all: List<WidgetCandidate>): List<WidgetCandidate> {
    val drop = all.filter { it.twin != null }.groupBy { it.twin }.values.flatMap { group ->
      val events = group.filter { it.kind == WidgetEventSource.KIND }; val reminders = group.filter { it.kind == WidgetReminderSource.KIND_REMINDER }
      if (events.isEmpty() || reminders.isEmpty()) emptyList() else if (reminders.any { it.band < 6 }) events else reminders
    }.toSet()
    return all.filter { it !in drop }
  }

  /** The text without case, accents or punctuation: what "the same text" means. */
  fun plain(text: String): String = java.text.Normalizer.normalize(text, java.text.Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "").lowercase(pt).replace(Regex("[^a-z0-9]+"), " ").trim()
  fun twin(text: String, at: Long): String = "${plain(text)}@${at / 60_000L}"

  private fun message(key: String, title: String, detail: String, now: Long, zone: ZoneId, transitions: List<Long>, untimed: List<WidgetRow> = emptyList()) =
    WidgetScreen("msg:$key", "Aegis", WidgetTone.GRAY, title, detail, untimed = untimed, nextChangeAt = future(now, transitions))

  /** Always later than [now], so the alarm that redraws the widget can never fire at once in a loop. */
  fun future(now: Long, transitions: List<Long>): Long = transitions.filter { it > now }.minOrNull() ?: (now + 6 * 3_600_000L)

  private fun since(c: WidgetContext): String {
    val day = c.dayOf(c.copy.fetchedAt)
    return if (c.dayOf(c.now).toEpochDay() - day.toEpochDay() <= 1L) "ontem, ${c.clock(c.copy.fetchedAt)}"
    else DayOfWeek.from(day).getDisplayName(TextStyle.FULL, pt).substringBefore('-')
  }

  /** Tasks with no time and the ones he only saw: never alone on the widget, always in the small window. */
  private fun untimedRows(c: WidgetContext): List<WidgetRow> {
    // The shopping list has no Feito here (that would close all of it): away from a market it is a row that opens the list.
    val list = c.copy.shopping?.takeIf { c.marketUntil <= c.now }?.let { s ->
      val left = WidgetShopQueue.shown(s.items, c.shopQueue).filter { !it.done }
      if (left.isEmpty()) null else WidgetRow("Lista de compras", left.joinToString(", ") { it.text }, null, WidgetTap.Reminder(s.id))
    }
    return (listOfNotNull(list) + c.copy.reminders
      .filter { (it.phase == "untimed" || it.phase == "seen") && it.tripItemId == null && !c.hidden(it.id, it.generation) }
      .map { WidgetRow(it.text, missing(it) ?: "", WidgetAnswer(it.id, it.revision, it.generation), WidgetTap.Reminder(it.id)) }).take(MAX_UNTIMED)
  }

  /** "estender as roupas e dar uma geral": what is still missing of an item list. */
  fun missing(r: WidgetReminder): String? = r.items.filter { !it.done }.map { it.text }.takeIf { it.isNotEmpty() }?.joinToString(", ")
}

internal object WidgetReminderSource : WidgetSource {
  private fun twin(r: WidgetReminder): String? = r.dueAt?.let { NodeWidgetState.twin(r.text, it) }
  private fun rang(c: WidgetContext, r: WidgetReminder): Long = c.copy.firstRang[r.id] ?: r.triggeredAt ?: c.copy.fetchedAt
  override fun candidates(c: WidgetContext): List<WidgetCandidate> = c.copy.reminders.filter { it.tripItemId == null && !c.hidden(it.id, it.generation) }.mapNotNull { r ->
    val tap = WidgetTap.Reminder(r.id); val answer = WidgetAnswer(r.id, r.revision, r.generation)
    when (r.phase) {
      "rang", "failed" -> {
        val at = rang(c, r)
        if (c.now >= at + NodeWidgetState.ORDINARY_MS) return@mapNotNull null
        val urgent = r.phase == "rang" && r.urgent && c.now < at + NodeWidgetState.URGENT_MS
        val detail = NodeWidgetState.missing(r) ?: when {
          r.phase == "failed" -> "era às ${c.clock(r.dueAt ?: at)}"
          r.urgent && r.returns > 0 -> "Insistindo desde ${c.clock(at)}"
          else -> "tocou às ${c.clock(at)}"
        }
        WidgetCandidate(if (urgent) 1 else 5, if (urgent) at else -at, KIND_REMINDER, r.id, at,
          if (urgent) "Agora" else if (r.phase == "failed") "Não chegou" else "Lembrete", if (urgent) WidgetTone.GOLD else WidgetTone.ACCENT,
          r.text, detail, answer = answer, snooze = r.phase == "rang", tap = tap, twin = twin(r))
      }
      "scheduled" -> {
        val due = r.dueAt ?: return@mapNotNull null
        if (due > c.now) {
          if (due > c.now + NodeWidgetState.AHEAD_MS) return@mapNotNull null
          val today = c.dayOf(due) == c.dayOf(c.now)
          WidgetCandidate(6, due, KIND_REMINDER, r.id, due, if (today) "Hoje" else "Amanhã", WidgetTone.ACCENT, r.text,
            "${if (today) "Hoje" else "Amanhã"} às ${c.clock(due)}", tap = tap, twin = twin(r))
        } else if (c.now < due + NodeWidgetState.ORDINARY_MS) {
          // The copy is old and the time passed: it may have rung, and nobody here knows. Say only the hour.
          WidgetCandidate(5, -due, KIND_REMINDER, r.id, due, "Lembrete", WidgetTone.ACCENT, r.text, NodeWidgetState.missing(r) ?: "era às ${c.clock(due)}", answer = answer, tap = tap, twin = twin(r))
        } else null
      }
      else -> null
    }
  }
  override fun transitions(c: WidgetContext): List<Long> = c.copy.reminders.flatMap { r ->
    when (r.phase) {
      "rang", "failed" -> rang(c, r).let { listOf(it + NodeWidgetState.URGENT_MS, it + NodeWidgetState.ORDINARY_MS) }
      "scheduled" -> r.dueAt?.let { listOf(it - NodeWidgetState.AHEAD_MS, it, it + NodeWidgetState.ORDINARY_MS) } ?: emptyList()
      else -> emptyList()
    }
  }
  const val KIND_REMINDER = 3
}

internal object WidgetNoticeSource : WidgetSource {
  const val KIND = 4
  private fun shown(c: WidgetContext): WidgetNotice? = c.copy.notice?.takeIf { it.key !in c.copy.seenNotices && c.now < it.at + NodeWidgetState.NOTICE_MS && c.now >= it.at }
  override fun candidates(c: WidgetContext): List<WidgetCandidate> = listOfNotNull(shown(c)).map { n ->
    // A notice with no headline of its own (the generic "Aegis") uses the first sentence of its body.
    val generic = n.title.isBlank() || n.title == "Aegis"
    val sentence = n.body.trim().split(Regex("(?<=[.!?])\\s+"), limit = 2)
    val title = if (generic) sentence[0] else n.title
    val detail = if (generic) sentence.getOrElse(1) { "" } else n.body
    WidgetCandidate(5, -n.at, KIND, n.messageId ?: n.conversationId, n.at, "Aviso · ${c.clock(n.at)}", WidgetTone.VIOLET, title, detail,
      hint = "Toque para abrir a conversa", tap = WidgetTap.Conversation(n.conversationId, n.messageId))
  }
  override fun transitions(c: WidgetContext): List<Long> = c.copy.notice?.let { listOf(it.at + NodeWidgetState.NOTICE_MS) } ?: emptyList()
}
