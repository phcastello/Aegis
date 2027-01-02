package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant

/** The widget's offline copy and the rules that change it. Pure except [NodeWidgetStore]; the JVM tests run these rules as they are. */
internal object NodeWidgetCopyRules {
  const val MAX_BYTES = 262_144
  private const val MAX_TEXT = 600
  private const val MAX_LIST = 30
  private const val MAX_SHOPPING = 60

  /** Unknown or broken input is refused whole: the copy the widget already has stays. */
  fun parse(nodeId: String, response: JSONObject, now: Long, previous: WidgetCopy?): WidgetCopy {
    val reminders = response.getJSONArray("reminders").let { list -> (0 until minOf(list.length(), 60)).map { reminder(list.getJSONObject(it)) } }
    val notice = response.optJSONObject("notice")?.let { n ->
      WidgetNotice(n.getString("conversationId"), n.optString("messageId").ifEmpty { null }, n.getString("title").take(120), n.getString("body").take(MAX_TEXT), instant(n.getString("at")))
    }
    val trips = response.optJSONArray("trips")?.let { list -> (0 until minOf(list.length(), MAX_LIST)).map { trip(list.getJSONObject(it)) } }.orEmpty()
    // null (or missing) means the server could not read the calendar this time: the phone keeps the appointments it had.
    val events = if (response.isNull("events")) previous?.events.orEmpty()
      else response.getJSONArray("events").let { list -> (0 until minOf(list.length(), MAX_LIST)).map { event(list.getJSONObject(it)) } }
    val firstRang = reminders.filter { it.phase == "rang" || it.phase == "failed" }
      .associate { it.id to (previous?.firstRang?.get(it.id) ?: it.triggeredAt ?: now) }
    // The server reads the list from its own database, so null here is an answer (no list yet), not a failure: nothing is kept.
    val shopping = response.optJSONObject("shopping")?.let { shoppingOf(it.getString("id"), it.optJSONArray("items")) }
    return WidgetCopy(nodeId, now, reminders, notice, firstRang, previous?.answered.orEmpty(), previous?.seenNotices.orEmpty(), previous?.localChangeAt ?: 0, trips, events, shopping)
  }

  /** The list and its items by full text. [id] must be the identifier of a reminder; an item with no text is refused whole. */
  fun shoppingOf(id: String, items: JSONArray?): WidgetShopping {
    require(java.util.UUID.fromString(id).toString() == id)
    val list = items?.let { l -> (0 until minOf(l.length(), MAX_SHOPPING)).map { l.getJSONObject(it).let { i -> WidgetItem(i.getString("text").take(WidgetShopQueue.MAX_TEXT), i.getBoolean("done")) } } }.orEmpty()
    return WidgetShopping(id, list)
  }

  private fun reminder(o: JSONObject): WidgetReminder {
    val id = o.getString("reminderId"); require(java.util.UUID.fromString(id).toString() == id)
    val items = o.optJSONArray("items")?.let { l -> (0 until l.length()).map { l.getJSONObject(it).let { i -> WidgetItem(i.getString("text").take(MAX_TEXT), i.getBoolean("done")) } } }.orEmpty()
    return WidgetReminder(id, o.getString("text").take(MAX_TEXT), if (o.isNull("dueAt")) null else instant(o.getString("dueAt")), o.getString("phase"), o.optBoolean("urgent"),
      o.getLong("revision"), o.getLong("generation"), if (o.isNull("triggeredAt")) null else instant(o.getString("triggeredAt")), o.optInt("returns"), items,
      text(o, "tripItemId", 36)?.also { require(java.util.UUID.fromString(it).toString() == it) }, text(o, "tripNotice", 8))
  }

  /** A text that may be JSON null (org.json on Android would turn null into the word "null"). */
  private fun text(o: JSONObject, key: String, max: Int): String? = if (o.isNull(key)) null else o.getString(key).take(max).ifBlank { null }

  private fun trip(o: JSONObject): WidgetTrip {
    val id = o.getString("id"); require(java.util.UUID.fromString(id).toString() == id)
    val zone = o.getString("startZone"); java.time.ZoneId.of(zone)
    return WidgetTrip(id, o.getString("kind").take(12), o.getString("title").take(120), text(o, "place", 300), text(o, "details", 300), instant(o.getString("startsAt")), zone,
      o.optInt("leadMinutes").coerceIn(0, 1440), text(o, "check", 120))
  }

  private fun event(o: JSONObject): WidgetEvent =
    WidgetEvent(o.getString("id").take(200), o.getString("title").take(120), instant(o.getString("start")), text(o, "location", 120), safeLink(text(o, "link", 600)), o.optBoolean("fromGmail"))

  /** Tapping an appointment opens it in the calendar: only an https address on google.com leaves the app. */
  fun safeLink(url: String?): String? = url?.takeIf { it.startsWith("https://") }?.takeIf {
    runCatching { java.net.URI(it).host }.getOrNull()?.let { h -> h == "google.com" || h.endsWith(".google.com") } == true
  }

  private fun instant(text: String): Long = Instant.parse(text).toEpochMilli()

  /**
   * A fetch that started before the last notification or tap would erase what just arrived: drop it and ask again once.
   * Otherwise the server is the truth, and answers older than this fetch are forgotten.
   */
  fun merge(copy: WidgetCopy?, nodeId: String, response: JSONObject, startedAt: Long, now: Long): Pair<WidgetCopy?, Boolean> {
    if (copy != null && copy.nodeId == nodeId && copy.localChangeAt > startedAt) return copy to true
    val base = copy?.takeIf { it.nodeId == nodeId }
    val parsed = parse(nodeId, response, now, base)
    val answered = parsed.answered.filterValues { it.at > startedAt }
    return parsed.copy(answered = answered, seenNotices = parsed.seenNotices.filter { id -> parsed.notice?.key == id }.toSet()) to false
  }

  /** A reminder that rang on this phone: shown at once from the notification, before any fetch confirms it. */
  fun notified(copy: WidgetCopy?, nodeId: String, id: String, text: String, revision: Long, generation: Long, now: Long): WidgetCopy {
    val base = copy?.takeIf { it.nodeId == nodeId } ?: WidgetCopy(nodeId, now, emptyList(), null)
    val known = base.reminders.firstOrNull { it.id == id }
    val clean = text.removePrefix("Lembrete: ").take(MAX_TEXT)
    val entry = WidgetReminder(id, known?.text ?: clean, known?.dueAt, "rang", known?.urgent ?: false, revision, generation, now, known?.returns ?: 0, known?.items.orEmpty(), known?.tripItemId, known?.tripNotice)
    val answered = base.answered.filterValues { it.generation >= generation }.filterKeys { it != id || (base.answered[id]?.generation ?: 0) >= generation }
    return base.copy(reminders = base.reminders.filter { it.id != id } + entry, firstRang = base.firstRang + (id to (base.firstRang[id] ?: now)), answered = answered, localChangeAt = now)
  }

  fun withdrawn(copy: WidgetCopy?, id: String, generation: Long, now: Long): WidgetCopy? = copy?.let { c ->
    val gone = c.reminders.firstOrNull { it.id == id }?.let { it.generation <= generation } == true
    if (!gone) c else c.copy(reminders = c.reminders.filter { it.id != id }, firstRang = c.firstRang - id, localChangeAt = now)
  }

  fun noticed(copy: WidgetCopy?, nodeId: String, notice: WidgetNotice, now: Long): WidgetCopy =
    (copy?.takeIf { it.nodeId == nodeId } ?: WidgetCopy(nodeId, now, emptyList(), null)).let { it.copy(notice = notice, localChangeAt = now) }

  /** Feito or "+10 min" was tapped: the item disappears now and stays away until a fetch that began later has run. */
  fun answered(copy: WidgetCopy?, id: String, generation: Long, now: Long): WidgetCopy? = copy?.copy(
    answered = copy.answered + (id to WidgetAnswered(generation, now)), firstRang = copy.firstRang - id, localChangeAt = now)

  fun noticeSeen(copy: WidgetCopy?, messageId: String, now: Long): WidgetCopy? = copy?.copy(seenNotices = copy.seenNotices + messageId, localChangeAt = now)

  fun toJson(c: WidgetCopy): JSONObject = JSONObject().put("v", 1).put("nodeId", c.nodeId).put("fetchedAt", c.fetchedAt).put("localChangeAt", c.localChangeAt)
    .put("reminders", JSONArray(c.reminders.map { r ->
      JSONObject().put("id", r.id).put("text", r.text).put("dueAt", r.dueAt ?: JSONObject.NULL).put("phase", r.phase).put("urgent", r.urgent).put("revision", r.revision)
        .put("generation", r.generation).put("triggeredAt", r.triggeredAt ?: JSONObject.NULL).put("returns", r.returns)
        .put("tripItemId", r.tripItemId ?: JSONObject.NULL).put("tripNotice", r.tripNotice ?: JSONObject.NULL)
        .put("items", JSONArray(r.items.map { JSONObject().put("text", it.text).put("done", it.done) }))
    }))
    .put("trips", JSONArray(c.trips.map { t ->
      JSONObject().put("id", t.id).put("kind", t.kind).put("title", t.title).put("place", t.place ?: JSONObject.NULL).put("details", t.details ?: JSONObject.NULL)
        .put("startsAt", t.startsAt).put("zone", t.zone).put("leadMinutes", t.leadMinutes).put("check", t.check ?: JSONObject.NULL)
    }))
    .put("events", JSONArray(c.events.map { e ->
      JSONObject().put("id", e.id).put("title", e.title).put("start", e.start).put("location", e.location ?: JSONObject.NULL).put("link", e.link ?: JSONObject.NULL).put("fromGmail", e.fromGmail)
    }))
    .put("shopping", c.shopping?.let { s -> JSONObject().put("id", s.id).put("items", JSONArray(s.items.map { JSONObject().put("text", it.text).put("done", it.done) })) } ?: JSONObject.NULL)
    .put("notice", c.notice?.let { JSONObject().put("conversationId", it.conversationId).put("messageId", it.messageId ?: JSONObject.NULL).put("title", it.title).put("body", it.body).put("at", it.at) } ?: JSONObject.NULL)
    .put("firstRang", JSONObject(c.firstRang.mapValues { it.value }))
    .put("answered", JSONObject(c.answered.mapValues { JSONObject().put("generation", it.value.generation).put("at", it.value.at) }))
    .put("seenNotices", JSONArray(c.seenNotices.toList()))

  fun fromJson(o: JSONObject): WidgetCopy {
    require(o.getInt("v") == 1)
    val list = o.getJSONArray("reminders")
    val reminders = (0 until list.length()).map { i ->
      val r = list.getJSONObject(i)
      WidgetReminder(r.getString("id"), r.getString("text"), if (r.isNull("dueAt")) null else r.getLong("dueAt"), r.getString("phase"), r.getBoolean("urgent"), r.getLong("revision"),
        r.getLong("generation"), if (r.isNull("triggeredAt")) null else r.getLong("triggeredAt"), r.getInt("returns"),
        r.getJSONArray("items").let { l -> (0 until l.length()).map { WidgetItem(l.getJSONObject(it).getString("text"), l.getJSONObject(it).getBoolean("done")) } },
        text(r, "tripItemId", 36), text(r, "tripNotice", 8))
    }
    // Files written before trips and the calendar joined have neither list: they read as empty.
    val tripList = o.optJSONArray("trips") ?: JSONArray(); val eventList = o.optJSONArray("events") ?: JSONArray()
    val trips = (0 until tripList.length()).map { i -> tripList.getJSONObject(i).let { t ->
      WidgetTrip(t.getString("id"), t.getString("kind"), t.getString("title"), text(t, "place", 300), text(t, "details", 300), t.getLong("startsAt"), t.getString("zone"), t.getInt("leadMinutes"), text(t, "check", 120)) } }
    val events = (0 until eventList.length()).map { i -> eventList.getJSONObject(i).let { e ->
      WidgetEvent(e.getString("id"), e.getString("title"), e.getLong("start"), text(e, "location", 120), safeLink(text(e, "link", 600)), e.getBoolean("fromGmail")) } }
    val n = o.optJSONObject("notice")
    val shopping = o.optJSONObject("shopping")?.let { s -> shoppingOf(s.getString("id"), s.getJSONArray("items")) }
    val rang = o.getJSONObject("firstRang"); val ans = o.getJSONObject("answered"); val seen = o.getJSONArray("seenNotices")
    return WidgetCopy(o.getString("nodeId"), o.getLong("fetchedAt"), reminders,
      n?.let { WidgetNotice(it.getString("conversationId"), if (it.isNull("messageId")) null else it.getString("messageId"), it.getString("title"), it.getString("body"), it.getLong("at")) },
      rang.keys().asSequence().associateWith { rang.getLong(it) },
      ans.keys().asSequence().associateWith { WidgetAnswered(ans.getJSONObject(it).getLong("generation"), ans.getJSONObject(it).getLong("at")) },
      (0 until seen.length()).map { seen.getString(it) }.toSet(), o.getLong("localChangeAt"), trips, events, shopping)
  }
}

/** widget-v1.json in the private no-backup folder, written whole through a temporary file. Another node id, sign-out or revocation erases it. */
internal object NodeWidgetStore {
  private const val FILE = "widget-v1.json"
  private val lock = Any()

  fun read(context: android.content.Context, nodeId: String?): WidgetCopy? = synchronized(lock) {
    val file = java.io.File(context.noBackupFilesDir, FILE)
    if (!file.isFile || file.length() > NodeWidgetCopyRules.MAX_BYTES) return null
    try { NodeWidgetCopyRules.fromJson(JSONObject(file.readText())).takeIf { it.nodeId == nodeId } ?: run { file.delete(); null } }
    catch (_: Exception) { null }
  }

  /** Read, change and write under one lock: a notification and a fetch never overwrite each other. */
  fun update(context: android.content.Context, nodeId: String, change: (WidgetCopy?) -> WidgetCopy?): WidgetCopy? = synchronized(lock) {
    val next = change(read(context, nodeId))
    val file = java.io.File(context.noBackupFilesDir, FILE)
    if (next == null) { file.delete(); return null }
    val temporary = java.io.File(context.noBackupFilesDir, "$FILE.tmp")
    temporary.writeText(NodeWidgetCopyRules.toJson(next).toString())
    check(temporary.renameTo(file) || file.delete() && temporary.renameTo(file))
    next
  }

  fun erase(context: android.content.Context) = synchronized(lock) { java.io.File(context.noBackupFilesDir, FILE).delete(); Unit }
}
