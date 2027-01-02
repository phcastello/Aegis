package com.aegis.node

import android.content.Context
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.ExistingWorkPolicy
import androidx.work.ListenableWorker
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import org.json.JSONArray
import org.json.JSONObject
import java.time.OffsetDateTime
import java.util.UUID
import java.util.concurrent.TimeUnit

/** The shopping list as the server sent it. Items keep their full text: that exact text is what a tick sends back. */
internal data class WidgetShopping(val id: String, val items: List<WidgetItem>)

/** One tick (or untick) made on the widget, waiting for the server. [text] is the item's full text, never a position. */
internal data class WidgetShopTap(val id: String, val text: String, val done: Boolean, val at: Long)

/**
 * The shopping list on the widget: while the phone's geofence says he is in a market and the list has something left, it takes the screen
 * (after an urgent reminder, the ticket to leave and an appointment within the hour) and each item is a checkbox.
 */
internal object WidgetShoppingSource : WidgetSource {
  const val KIND = 5
  /** After every appointment of the same band: a calendar hour is a promise to someone else. Epoch milliseconds stay far below this. */
  private const val AFTER_APPOINTMENTS = 1L shl 50

  override fun candidates(c: WidgetContext): List<WidgetCandidate> {
    val list = c.copy.shopping ?: return emptyList()
    if (c.marketUntil <= c.now) return emptyList()
    val items = WidgetShopQueue.shown(list.items, c.shopQueue)
    val left = items.filter { !it.done }
    if (left.isEmpty()) return emptyList()
    val title = if (left.size == 1) "Falta 1 item" else "Faltam ${left.size} itens"
    return listOf(WidgetCandidate(3, AFTER_APPOINTMENTS, KIND, list.id, null, "Compras · faltam ${left.size}", WidgetTone.GREEN, title, left.joinToString(", ") { it.text },
      tap = WidgetTap.Reminder(list.id), short = "Compras", shop = items))
  }

  /** The window that says he is still there ends by itself. */
  override fun transitions(c: WidgetContext): List<Long> = listOf(c.marketUntil)
}

/** Which places are markets, and whether the geofence says he is in one. Pure: the Android side only hands it the saved manifest and states. */
internal object WidgetMarket {
  /** A visit is short: evidence of being inside older than this no longer counts, so a missed exit cannot keep the list up all day. */
  const val WINDOW_MS = 3 * 3_600_000L
  // What his places are called: the place types are generic (property, outdoor...), so the words in the name or an alias decide.
  private val words = Regex("\\b(mercado|supermercado|hipermercado|minimercado|mercadinho|atacadao|atacarejo|sacolao|hortifruti|mercearia)\\b")

  fun isMarket(name: String, aliases: List<String>): Boolean = words.containsMatchIn(NodeWidgetState.plain("$name ${aliases.joinToString(" ")}"))

  /** The instant until which he counts as inside a market: the newest confirmed-inside evidence plus [WINDOW_MS]. 0 when none, or when the manifest is not this phone's or has expired. */
  fun until(manifest: JSONObject?, nodeId: String?, now: Long, state: (String) -> JSONObject?): Long {
    if (manifest == null || nodeId == null || manifest.optString("observerNodeId") != nodeId) return 0
    if (OffsetDateTime.parse(manifest.getString("leaseUntil")).toInstant().toEpochMilli() <= now) return 0
    val places = manifest.optJSONArray("places") ?: return 0
    var best = 0L
    for (i in 0 until places.length()) {
      val place = places.getJSONObject(i)
      val aliases = place.optJSONArray("aliases")?.let { a -> (0 until a.length()).map { a.getString(it) } }.orEmpty()
      if (!isMarket(place.optString("name"), aliases)) continue
      val s = state(place.getString("id")) ?: continue
      if (s.optString("confirmed") != "inside") continue
      best = maxOf(best, s.optLong("lastCapturedAt", 0).takeIf { it > 0 }?.plus(WINDOW_MS) ?: 0)
    }
    return if (best > now) best else 0
  }
}

/** The rules of the queue of ticks made on the widget. Pure; [NodeWidgetShoppingStore] only keeps it in a file. */
internal object WidgetShopQueue {
  const val MAX_TEXT = 80
  const val MAX_TAPS = 100

  /** The server accepts 1 to 80 characters on one line; anything else would be refused, so it never enters the queue. */
  fun valid(text: String) = text.isNotBlank() && text.length <= MAX_TEXT && text.none { it.isISOControl() }

  /** One entry per exact text, the last tap: ticking and unticking leaves what he last wanted, in the order he wanted it. */
  fun add(queue: List<WidgetShopTap>, tap: WidgetShopTap): List<WidgetShopTap> = (queue.filter { it.text != tap.text } + tap).takeLast(MAX_TAPS)

  /** The list as he sees it: what the server said, then his unsent taps on the items with exactly that text. Unticked first, ticked last. */
  fun shown(items: List<WidgetItem>, queue: List<WidgetShopTap>): List<WidgetItem> {
    val now = items.toMutableList()
    for (tap in queue) { val at = now.indexOfFirst { it.text == tap.text }; if (at >= 0) now[at] = now[at].copy(done = tap.done) }
    return now.filter { !it.done } + now.filter { it.done }
  }

  fun remove(queue: List<WidgetShopTap>, id: String): List<WidgetShopTap> = queue.filter { it.id != id }

  enum class Fate { DROP, WAIT, RETRY }

  /** What to do with the oldest tap when the server answered it with [status]. A refused tap is dropped, as on the screen; a missing login waits for him to open the app; a busy server keeps it. */
  fun fate(status: Int): Fate = when {
    status == 401 -> Fate.WAIT
    status in 400..499 && status != 408 && status != 429 -> Fate.DROP
    else -> Fate.RETRY
  }

  fun toJson(nodeId: String, queue: List<WidgetShopTap>): JSONObject = JSONObject().put("v", 1).put("nodeId", nodeId)
    .put("taps", JSONArray(queue.map { JSONObject().put("id", it.id).put("text", it.text).put("done", it.done).put("at", it.at) }))

  fun fromJson(o: JSONObject, nodeId: String?): List<WidgetShopTap> {
    if (o.getInt("v") != 1 || o.getString("nodeId") != nodeId) return emptyList()
    val l = o.getJSONArray("taps")
    return (0 until l.length()).map { l.getJSONObject(it) }.map { WidgetShopTap(it.getString("id"), it.getString("text"), it.getBoolean("done"), it.getLong("at")) }.filter { valid(it.text) }
  }
}

/** The queue in a private file that is not backed up, written whole through a temporary file. It is the phone's only memory of a tick until the server has it. */
internal object NodeWidgetShoppingStore {
  private const val FILE = "widget-shopping-queue-v1.json"
  private val lock = Any()

  fun read(c: Context, nodeId: String?): List<WidgetShopTap> = synchronized(lock) {
    val file = java.io.File(c.noBackupFilesDir, FILE)
    if (!file.isFile) return emptyList()
    try { WidgetShopQueue.fromJson(JSONObject(file.readText()), nodeId) } catch (_: Exception) { emptyList() }
  }

  fun update(c: Context, nodeId: String, change: (List<WidgetShopTap>) -> List<WidgetShopTap>): List<WidgetShopTap> = synchronized(lock) {
    val next = change(read(c, nodeId))
    val file = java.io.File(c.noBackupFilesDir, FILE)
    if (next.isEmpty()) { file.delete(); return emptyList() }
    val temporary = java.io.File(c.noBackupFilesDir, "$FILE.tmp")
    temporary.writeText(WidgetShopQueue.toJson(nodeId, next).toString())
    check(temporary.renameTo(file) || file.delete() && temporary.renameTo(file))
    next
  }

  /** Signed out or another phone identity: the ticks belong to nobody now. */
  fun erase(c: Context) = synchronized(lock) { java.io.File(c.noBackupFilesDir, FILE).delete(); Unit }
}

/** Sends the queue through the route the shopping screen and the chat use, one tap at a time, oldest first. */
internal object NodeWidgetShopping {
  private const val WORK = "aegis-widget-shopping"

  /** Records the tap before anything else, so it survives a restart, then asks for it to be sent when there is a network. */
  fun tap(c: Context, nodeId: String, text: String, done: Boolean, now: Long) {
    NodeWidgetShoppingStore.update(c, nodeId) { WidgetShopQueue.add(it, WidgetShopTap(UUID.randomUUID().toString(), text, done, now)) }
    requestFlush(c)
  }

  /** [replace]: a waiting retry (backing off for minutes) is started now instead of kept, for when the app opens or the phone wakes. */
  fun requestFlush(c: Context, replace: Boolean = false) {
    val request = OneTimeWorkRequestBuilder<NodeWidgetShoppingWorker>().setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
      .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 30, TimeUnit.SECONDS).build()
    WorkManager.getInstance(c.applicationContext).enqueueUniqueWork(WORK, if (replace) ExistingWorkPolicy.REPLACE else ExistingWorkPolicy.KEEP, request)
  }

  internal fun flush(c: Context): ListenableWorker.Result {
    val session = NodeNativeSession.read(c)
    if (session == null) { NodeWidgetShoppingStore.erase(c); return ListenableWorker.Result.success() }
    var sent = false
    try {
      while (true) {
        val tap = NodeWidgetShoppingStore.read(c, session.nodeId).firstOrNull() ?: break
        val body = JSONObject().put("action", if (tap.done) "tick" else "untick").put("items", JSONArray().put(tap.text))
        try {
          val response = NodeNativeSession.call(c, "POST", "/api/nodes/reminders/shopping", body, expectedScope = session.nodeId)
          sent = true; runCatching { applyAnswer(c, session.nodeId, response) }
        } catch (error: NodeNativeSession.HttpFailure) {
          when (WidgetShopQueue.fate(error.status)) {
            WidgetShopQueue.Fate.WAIT -> return ListenableWorker.Result.success()
            WidgetShopQueue.Fate.RETRY -> return ListenableWorker.Result.retry()
            WidgetShopQueue.Fate.DROP -> Unit
          }
        } catch (_: Exception) { return ListenableWorker.Result.retry() }
        NodeWidgetShoppingStore.update(c, session.nodeId) { WidgetShopQueue.remove(it, tap.id) }
      }
    } finally {
      if (sent) { NodeWidget.render(c); NodeWidget.requestFetch(c) }
    }
    return ListenableWorker.Result.success()
  }

  /** The route answers with the list after the change: the widget draws that, and an older fetch still on its way is discarded. */
  private fun applyAnswer(c: Context, nodeId: String, response: JSONObject) {
    val list = response.optJSONObject("reminder")
    val next = list?.let { NodeWidgetCopyRules.shoppingOf(it.getString("reminderId"), it.optJSONArray("items")) }
    NodeWidgetStore.update(c, nodeId) { it?.copy(shopping = next, localChangeAt = System.currentTimeMillis()) }
  }
}

class NodeWidgetShoppingWorker(context: Context, params: WorkerParameters) : Worker(context, params) {
  override fun doWork(): Result = try { NodeWidgetShopping.flush(applicationContext) } catch (_: Exception) { Result.retry() }
}
