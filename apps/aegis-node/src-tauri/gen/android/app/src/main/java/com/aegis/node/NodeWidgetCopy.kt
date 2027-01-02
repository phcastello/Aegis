package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant

/** The widget's offline copy and the rules that change it. Pure except [NodeWidgetStore]; the JVM tests run these rules as they are. */
internal object NodeWidgetCopyRules {
  const val MAX_BYTES = 262_144
  private const val MAX_TEXT = 600

  /** Unknown or broken input is refused whole: the copy the widget already has stays. */
  fun parse(nodeId: String, response: JSONObject, now: Long, previous: WidgetCopy?): WidgetCopy {
    val reminders = response.getJSONArray("reminders").let { list -> (0 until minOf(list.length(), 60)).map { reminder(list.getJSONObject(it)) } }
    val notice = response.optJSONObject("notice")?.let { n ->
      WidgetNotice(n.getString("conversationId"), n.optString("messageId").ifEmpty { null }, n.getString("title").take(120), n.getString("body").take(MAX_TEXT), instant(n.getString("at")))
    }
    val firstRang = reminders.filter { it.phase == "rang" || it.phase == "failed" }
      .associate { it.id to (previous?.firstRang?.get(it.id) ?: it.triggeredAt ?: now) }
    return WidgetCopy(nodeId, now, reminders, notice, firstRang, previous?.answered.orEmpty(), previous?.seenNotices.orEmpty(), previous?.localChangeAt ?: 0)
  }

  private fun reminder(o: JSONObject): WidgetReminder {
    val id = o.getString("reminderId"); require(java.util.UUID.fromString(id).toString() == id)
    val items = o.optJSONArray("items")?.let { l -> (0 until l.length()).map { l.getJSONObject(it).let { i -> WidgetItem(i.getString("text").take(MAX_TEXT), i.getBoolean("done")) } } }.orEmpty()
    return WidgetReminder(id, o.getString("text").take(MAX_TEXT), if (o.isNull("dueAt")) null else instant(o.getString("dueAt")), o.getString("phase"), o.optBoolean("urgent"),
      o.getLong("revision"), o.getLong("generation"), if (o.isNull("triggeredAt")) null else instant(o.getString("triggeredAt")), o.optInt("returns"), items)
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
    return parsed.copy(answered = answered, seenNotices = parsed.seenNotices.filter { id -> parsed.notice?.messageId == id }.toSet()) to false
  }

  /** A reminder that rang on this phone: shown at once from the notification, before any fetch confirms it. */
  fun notified(copy: WidgetCopy?, nodeId: String, id: String, text: String, revision: Long, generation: Long, now: Long): WidgetCopy {
    val base = copy?.takeIf { it.nodeId == nodeId } ?: WidgetCopy(nodeId, now, emptyList(), null)
    val known = base.reminders.firstOrNull { it.id == id }
    val clean = text.removePrefix("Lembrete: ").take(MAX_TEXT)
    val entry = WidgetReminder(id, known?.text ?: clean, known?.dueAt, "rang", known?.urgent ?: false, revision, generation, now, known?.returns ?: 0, known?.items.orEmpty())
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
        .put("items", JSONArray(r.items.map { JSONObject().put("text", it.text).put("done", it.done) }))
    }))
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
        r.getJSONArray("items").let { l -> (0 until l.length()).map { WidgetItem(l.getJSONObject(it).getString("text"), l.getJSONObject(it).getBoolean("done")) } })
    }
    val n = o.optJSONObject("notice")
    val rang = o.getJSONObject("firstRang"); val ans = o.getJSONObject("answered"); val seen = o.getJSONArray("seenNotices")
    return WidgetCopy(o.getString("nodeId"), o.getLong("fetchedAt"), reminders,
      n?.let { WidgetNotice(it.getString("conversationId"), if (it.isNull("messageId")) null else it.getString("messageId"), it.getString("title"), it.getString("body"), it.getLong("at")) },
      rang.keys().asSequence().associateWith { rang.getLong(it) },
      ans.keys().asSequence().associateWith { WidgetAnswered(ans.getJSONObject(it).getLong("generation"), ans.getJSONObject(it).getLong("at")) },
      (0 until seen.length()).map { seen.getString(it) }.toSet(), o.getLong("localChangeAt"))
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
