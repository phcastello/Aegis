package com.aegis.node

import java.text.Normalizer
import java.time.Instant
import java.time.ZoneId

/**
 * The bus ticket on the widget. Transport (flight, ground) goes through three bands as the hour comes: "Hoje" from midnight of the day, "Hora de ir"
 * from the lead time before departure until 30 minutes after it, and before the day starts it is just "the next thing" within 24 hours.
 * Lodging and other items are only ever "the next thing". What is not stored is not shown.
 */
internal object WidgetTripSource : WidgetSource {
  const val KIND = 1
  const val LEAVE_AFTER_MS = 30 * 60_000L
  /** Transport in the first band comes after every reminder in it: a reminder is one tap, the bus will still be there. Epoch milliseconds stay far below this. */
  private const val AFTER_REMINDERS = 1L shl 50
  private val seatWords = Regex("(?iu)\\b(plataforma|portão|portao|poltrona|assento)\\s*(?:n[º°o.]?\\s*)?[:\\-]?\\s*([a-z]?\\d{1,3}[a-z]?)\\b")
  private val labels = listOf("plataforma" to "Plataforma", "portao" to "Portão", "poltrona" to "Poltrona", "assento" to "Assento")

  private fun isTransport(t: WidgetTrip) = t.kind == "flight" || t.kind == "ground"
  private fun goAt(t: WidgetTrip) = t.startsAt - t.leadMinutes * 60_000L
  private fun zone(t: WidgetTrip): ZoneId = ZoneId.of(t.zone)
  private fun dayStart(t: WidgetTrip): Long = Instant.ofEpochMilli(t.startsAt).atZone(zone(t)).toLocalDate().atStartOfDay(zone(t)).toInstant().toEpochMilli()

  /** "Ônibus" when the words say bus or station, "Trem" for train, "Voo" by kind, otherwise just "Saída". */
  fun noun(t: WidgetTrip): String {
    if (t.kind == "flight") return "Voo"
    val text = NodeWidgetState.plain("${t.title} ${t.place.orEmpty()} ${t.details.orEmpty()}")
    return when { Regex("\\b(onibus|rodoviaria)\\b").containsMatchIn(text) -> "Ônibus"; Regex("\\btrem\\b").containsMatchIn(text) -> "Trem"; else -> "Saída" }
  }

  /** "Plataforma 7 · Poltrona 12 · Rodoviária do Tietê". Only what was stored; with none of the four, the route; "confira" at the end when something is unchecked. */
  fun detail(t: WidgetTrip): String {
    val found = linkedMapOf<String, String>()
    for (m in seatWords.findAll("${t.place.orEmpty()} ${t.details.orEmpty()}")) {
      val key = Normalizer.normalize(m.groupValues[1].lowercase(), Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "")
      found.getOrPut(key) { m.groupValues[2].uppercase() }
    }
    val facts = labels.mapNotNull { (key, name) -> found[key]?.let { "$name $it" } }
    val place = t.place?.let { seatWords.replace(it, "").trim(' ', ',', '-', '·', ';', ':') }?.ifBlank { null }
    return (facts.ifEmpty { listOf(t.title) } + listOfNotNull(place, if (t.check != null) "confira" else null)).joinToString(" · ")
  }

  private fun title(c: WidgetContext, t: WidgetTrip): String {
    val at = Instant.ofEpochMilli(t.startsAt)
    // The hour is the place's own; when the phone is somewhere else it says so instead of converting without a word.
    val note = if (zone(t).rules.getOffset(at) != c.zone.rules.getOffset(at)) " (hora do lugar)" else ""
    val time = "${NodeWidgetState.hhmm(t.startsAt, zone(t))}$note"
    return if (isTransport(t)) "${noun(t)} às $time" else t.title
  }

  private fun goAnswer(c: WidgetContext, t: WidgetTrip): WidgetAnswer? =
    c.copy.reminders.firstOrNull { it.tripItemId == t.id && it.tripNotice == "go" && it.phase == "rang" && !c.hidden(it.id, it.generation) }
      ?.let { WidgetAnswer(it.id, it.revision, it.generation) }

  override fun candidates(c: WidgetContext): List<WidgetCandidate> = c.copy.trips.mapNotNull { t ->
    val start = t.startsAt
    val today = c.dayOf(start) == c.dayOf(c.now)
    if (isTransport(t)) when {
      c.now >= start + LEAVE_AFTER_MS -> null
      c.now >= goAt(t) -> WidgetCandidate(1, AFTER_REMINDERS + start, KIND, t.id, start, "Hora de ir", WidgetTone.GOLD, title(c, t), detail(t),
        answer = goAnswer(c, t), footer = WidgetFooter("Sair até as ", NodeWidgetState.hhmm(goAt(t), zone(t)), ""), short = noun(t))
      c.now >= dayStart(t) -> WidgetCandidate(4, start, KIND, t.id, start, "Hoje", WidgetTone.ACCENT, title(c, t), detail(t), short = noun(t))
      start - c.now <= NodeWidgetState.AHEAD_MS -> WidgetCandidate(6, start, KIND, t.id, start, if (today) "Hoje" else "Amanhã", WidgetTone.ACCENT, title(c, t), detail(t), short = noun(t))
      else -> null
    } else if (start > c.now && start - c.now <= NodeWidgetState.AHEAD_MS) {
      WidgetCandidate(6, start, KIND, t.id, start, if (today) "Hoje" else "Amanhã", WidgetTone.ACCENT, title(c, t),
        "${if (today) "Hoje" else "Amanhã"} às ${NodeWidgetState.hhmm(start, zone(t))}")
    } else null
  }

  override fun transitions(c: WidgetContext): List<Long> = c.copy.trips.flatMap { t ->
    listOf(t.startsAt - NodeWidgetState.AHEAD_MS, dayStart(t), goAt(t), t.startsAt, t.startsAt + LEAVE_AFTER_MS)
  }
}

/** The calendar on the widget: an appointment comes up an hour before ("Em 40 min", counting down by fives) and leaves ten minutes after it began. */
internal object WidgetEventSource : WidgetSource {
  const val KIND = 2
  const val BEFORE_MS = 60 * 60_000L
  const val AFTER_MS = 10 * 60_000L
  private const val FIVE = 5 * 60_000L
  /** What Google made out of an e-mail is the same thing as a stored trip item near it. */
  private const val SAME_TRIP_MS = 30 * 60_000L

  /** "Em 40 min" (down to the five below), "Já vai começar" in the last five minutes, "Começou" after. The exact hour is always in the detail. */
  fun label(now: Long, start: Long): String = when {
    now >= start -> "Começou"
    start - now <= FIVE -> "Já vai começar"
    else -> "Em ${(start - now) / 60_000L / 5 * 5} min"
  }

  override fun candidates(c: WidgetContext): List<WidgetCandidate> = c.copy.events.filter { e -> !(e.fromGmail && c.copy.trips.any { kotlin.math.abs(it.startsAt - e.start) < SAME_TRIP_MS }) }.mapNotNull { e ->
    val tap = e.link?.let { WidgetTap.Link(it) } ?: WidgetTap.App
    val place = e.location?.let { " · $it" }.orEmpty()
    val twin = NodeWidgetState.twin(e.title, e.start)
    when {
      c.now >= e.start + AFTER_MS -> null
      c.now >= e.start - BEFORE_MS -> WidgetCandidate(3, e.start, KIND, e.id, e.start, label(c.now, e.start), WidgetTone.ACCENT, e.title, "${c.clock(e.start)}$place", tap = tap, twin = twin)
      e.start - c.now <= NodeWidgetState.AHEAD_MS -> {
        val today = c.dayOf(e.start) == c.dayOf(c.now)
        WidgetCandidate(6, e.start, KIND, e.id, e.start, if (today) "Hoje" else "Amanhã", WidgetTone.ACCENT, e.title,
          "${if (today) "Hoje" else "Amanhã"} às ${c.clock(e.start)}$place", tap = tap, twin = twin)
      }
      else -> null
    }
  }

  override fun transitions(c: WidgetContext): List<Long> = c.copy.events.flatMap { e ->
    // The label rounds down, so it drops to the next five one millisecond after each multiple of five; "Já vai começar" and the entry are exact.
    listOf(e.start - NodeWidgetState.AHEAD_MS, e.start - BEFORE_MS, e.start - FIVE, e.start, e.start + AFTER_MS) + (2..12).map { e.start - it * FIVE + 1 }
  }
}
