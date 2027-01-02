package com.aegis.node

import android.app.AlarmManager
import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.graphics.Typeface
import android.net.Uri
import android.os.Build
import android.text.SpannableString
import android.text.SpannableStringBuilder
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.text.style.StrikethroughSpan
import android.text.style.StyleSpan
import android.text.style.TypefaceSpan
import android.util.SizeF
import android.widget.RemoteViews
import androidx.work.*
import org.json.JSONObject
import java.time.ZoneId
import java.util.Locale
import java.util.UUID
import java.util.concurrent.TimeUnit

/**
 * The home-screen widget: one thing that matters now (NodeWidgetState), drawn in three sizes, offline from its own copy.
 * It exists only while a widget is on the screen: with none, there is no fetch, no alarm and no scheduled work.
 */
object NodeWidget {
  const val ACTION_TICK = "com.aegis.node.widget.tick"
  const val ACTION_ANSWER = "com.aegis.node.widget.answer"
  const val ACTION_SHOP = "com.aegis.node.widget.shop"
  private const val PREFS = "aegis-widget-state"
  private const val FETCH = "aegis-widget-fetch"
  private const val PERIODIC = "aegis-widget-periodic"
  private const val IGNORE_AFTER_CHANGE_MS = 700L
  private const val UNLOCK_STALE_MS = 10 * 60_000L
  private val pt = Locale.forLanguageTag("pt-BR")

  private fun prefs(c: Context) = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
  private fun ids(c: Context): IntArray = AppWidgetManager.getInstance(c).getAppWidgetIds(ComponentName(c, NodeWidgetProvider::class.java))
  fun hasWidgets(c: Context): Boolean = ids(c.applicationContext).isNotEmpty()

  internal fun screen(c: Context, now: Long = System.currentTimeMillis()): Pair<WidgetScreen, Int> {
    val session = NodeNativeSession.read(c)
    val copy = session?.let { NodeWidgetStore.read(c, it.nodeId) }
    val pending = if (session == null) emptySet() else runCatching { NodeReminderActions.pendingReminderIds(c) }.getOrDefault(emptySet())
    val signedIn = session != null && !prefs(c).getBoolean("authFailed", false)
    val market = if (session == null) 0L else runCatching { NodeGeofences.marketUntil(c, session.nodeId, now) }.getOrDefault(0L)
    val taps = if (session == null) emptyList() else NodeWidgetShoppingStore.read(c, session.nodeId)
    return NodeWidgetState.compute(now, ZoneId.systemDefault(), copy, pending, signedIn, market, taps) to (pending.size + taps.size)
  }

  /** Draws every placed widget from the copy, with no network, and sets the one alarm for the next change. */
  fun render(context: Context) {
    val app = context.applicationContext
    val placed = ids(app)
    if (placed.isEmpty()) { cancelAlarm(app); return }
    val now = System.currentTimeMillis()
    val (screen, waiting) = screen(app, now)
    val store = prefs(app)
    if (store.getString("mainKey", null) != screen.key) store.edit().putString("mainKey", screen.key).putLong("mainSince", now).apply()
    val nodeId = NodeNativeSession.read(app)?.nodeId
    AppWidgetManager.getInstance(app).updateAppWidget(placed, NodeWidgetView.build(app, screen, waiting, nodeId))
    scheduleAlarm(app, screen.nextChangeAt)
  }

  private fun alarmIntent(c: Context) = PendingIntent.getBroadcast(c, 0, Intent(c, NodeWidgetProvider::class.java).setAction(ACTION_TICK), PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
  /** RTC, not wake-up: with the screen off nothing runs, and the next draw happens when the phone wakes. One alarm; the new one replaces the old. */
  private fun scheduleAlarm(c: Context, at: Long) {
    val manager = c.getSystemService(AlarmManager::class.java)
    val exact = Build.VERSION.SDK_INT < Build.VERSION_CODES.S || manager.canScheduleExactAlarms()
    try { if (exact) manager.setExact(AlarmManager.RTC, at, alarmIntent(c)) else manager.set(AlarmManager.RTC, at, alarmIntent(c)) }
    catch (_: SecurityException) { manager.set(AlarmManager.RTC, at, alarmIntent(c)) }
  }
  private fun cancelAlarm(c: Context) = c.getSystemService(AlarmManager::class.java).cancel(alarmIntent(c))

  internal fun onEnabled(c: Context) { schedulePeriodic(c); requestFetch(c, 0) }
  internal fun onDisabled(c: Context) {
    val work = WorkManager.getInstance(c)
    work.cancelUniqueWork(FETCH); work.cancelUniqueWork(PERIODIC); cancelAlarm(c)
  }
  internal fun schedulePeriodic(c: Context) {
    val request = PeriodicWorkRequestBuilder<NodeWidgetFetchWorker>(60, TimeUnit.MINUTES).setConstraints(online()).build()
    WorkManager.getInstance(c).enqueueUniquePeriodicWork(PERIODIC, ExistingPeriodicWorkPolicy.KEEP, request)
  }
  private fun online() = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()

  /** One fetch after a short wait; a newer request replaces the waiting one. Nothing is scheduled when no widget is placed. */
  fun requestFetch(context: Context, delaySeconds: Long = 2, again: Boolean = false) {
    val c = context.applicationContext
    if (!hasWidgets(c)) return
    val request = OneTimeWorkRequestBuilder<NodeWidgetFetchWorker>().setConstraints(online()).setInitialDelay(delaySeconds, TimeUnit.SECONDS)
      .setInputData(Data.Builder().putBoolean("again", again).build()).setBackoffCriteria(BackoffPolicy.LINEAR, 30, TimeUnit.SECONDS).build()
    WorkManager.getInstance(c).enqueueUniqueWork(FETCH, ExistingWorkPolicy.REPLACE, request)
  }

  fun fetchesToday(c: Context): Int = prefs(c).let { if (it.getLong("fetchDay", -1) == System.currentTimeMillis() / 86_400_000L) it.getInt("fetchCount", 0) else 0 }
  private fun countFetch(c: Context) {
    val day = System.currentTimeMillis() / 86_400_000L; val p = prefs(c)
    p.edit().putLong("fetchDay", day).putInt("fetchCount", if (p.getLong("fetchDay", -1) == day) p.getInt("fetchCount", 0) + 1 else 1).apply()
  }

  internal fun fetch(c: Context, attempt: Int, again: Boolean): ListenableWorker.Result {
    if (!hasWidgets(c)) return ListenableWorker.Result.success()
    val session = NodeNativeSession.read(c)
    if (session == null) { NodeWidgetStore.erase(c); render(c); return ListenableWorker.Result.success() }
    countFetch(c)
    val startedAt = System.currentTimeMillis()
    return try {
      val response = NodeNativeSession.call(c, "GET", "/api/nodes/widget", expectedScope = session.nodeId, connectTimeoutMillis = 5000, readTimeoutMillis = 10000)
      var discarded = false
      NodeWidgetStore.update(c, session.nodeId) { old -> NodeWidgetCopyRules.merge(old, session.nodeId, response, startedAt, System.currentTimeMillis()).also { discarded = it.second }.first }
      prefs(c).edit().putBoolean("authFailed", false).apply()
      render(c)
      // A notification arrived while this fetch ran: its answer is older than the notification. Ask once more.
      if (discarded && !again) requestFetch(c, 0, again = true)
      ListenableWorker.Result.success()
    } catch (error: NodeNativeSession.HttpFailure) {
      if (error.status == 401) { prefs(c).edit().putBoolean("authFailed", true).apply(); NodeWidgetStore.erase(c); render(c) }
      if (error.status in 500..599 && attempt < 1) ListenableWorker.Result.retry() else ListenableWorker.Result.success()
    } catch (_: Exception) {
      render(c)
      if (attempt < 1) ListenableWorker.Result.retry() else ListenableWorker.Result.success()
    }
  }

  // --- What arrives by notification changes the copy at once, before any fetch confirms it. ---
  internal fun onNotified(c: Context, nodeId: String, id: String, body: String, revision: Long, generation: Long) = guarded(c) {
    NodeWidgetStore.update(c, nodeId) { NodeWidgetCopyRules.notified(it, nodeId, id, body, revision, generation, System.currentTimeMillis()) }
    render(c); requestFetch(c)
  }
  internal fun onWithdrawn(c: Context, id: String, generation: Long) = guarded(c) {
    val nodeId = NodeNativeSession.read(c)?.nodeId ?: return@guarded
    NodeWidgetStore.update(c, nodeId) { NodeWidgetCopyRules.withdrawn(it, id, generation, System.currentTimeMillis()) }
    render(c)
  }
  internal fun onNotice(c: Context, nodeId: String, conversationId: String, messageId: String?, title: String, body: String) = guarded(c) {
    val now = System.currentTimeMillis()
    NodeWidgetStore.update(c, nodeId) { NodeWidgetCopyRules.noticed(it, nodeId, WidgetNotice(conversationId, messageId, title, body, now), now) }
    render(c); requestFetch(c)
  }
  /** He opened the conversation, from the widget or the notification: the notice goes away now. */
  internal fun noticeOpened(c: Context, conversationId: String, messageId: String?) = guarded(c) {
    val nodeId = NodeNativeSession.read(c)?.nodeId ?: return@guarded
    NodeWidgetStore.update(c, nodeId) { NodeWidgetCopyRules.noticeSeen(it, messageId ?: conversationId, System.currentTimeMillis()) }
    render(c)
  }
  /** Signed out or revoked: nothing private stays on the home screen or in the copy, with or without a network. */
  fun refresh(c: Context) {
    // With no widget placed nothing else runs, so the files of whoever signed out are erased here too.
    if (!hasWidgets(c.applicationContext)) runCatching { if (NodeNativeSession.read(c) == null) { NodeWidgetStore.erase(c); NodeWidgetShoppingStore.erase(c) } }
    refreshPlaced(c)
  }
  private fun refreshPlaced(c: Context) = guarded(c) {
    val nodeId = NodeNativeSession.read(c)?.nodeId
    if (nodeId == null) { NodeWidgetStore.erase(c); NodeWidgetShoppingStore.erase(c) }
    else if (NodeWidgetShoppingStore.read(c, nodeId).isNotEmpty()) NodeWidgetShopping.requestFlush(c, replace = true)
    render(c)
  }
  /** The geofence moved him in or out of a place: the list at the market comes or goes without any fetch. */
  internal fun onPlace(c: Context) = guarded(c) { render(c) }
  internal fun onUnlock(c: Context) = guarded(c) {
    val nodeId = NodeNativeSession.read(c)?.nodeId ?: return@guarded
    if (NodeWidgetShoppingStore.read(c, nodeId).isNotEmpty()) NodeWidgetShopping.requestFlush(c, replace = true)
    val copy = NodeWidgetStore.read(c, nodeId)
    if (copy == null || System.currentTimeMillis() - copy.fetchedAt > UNLOCK_STALE_MS) requestFetch(c)
  }
  /** A widget problem must never break the notification or the tap that caused it. */
  private inline fun guarded(c: Context, block: () -> Unit) { if (hasWidgets(c.applicationContext)) try { block() } catch (error: Exception) { notificationLog("widget", error) } }

  /** The tap was made on a screen that is no longer the one drawn, or within 700 ms of a change of screen. */
  private fun staleTap(c: Context, key: String?, now: Long): Boolean =
    key != null && prefs(c).let { it.getString("mainKey", null) != key || now - it.getLong("mainSince", 0) < IGNORE_AFTER_CHANGE_MS }

  /** A checkbox of the shopping list. The tick is written to the phone's own queue first, so a dead network or a restart cannot lose it; the item text is the one drawn, in full. */
  internal fun shop(c: Context, intent: Intent) {
    val session = NodeNativeSession.read(c) ?: return
    val text = intent.getStringExtra("shopText") ?: return
    if (intent.getStringExtra("scopeNodeId") != session.nodeId || !WidgetShopQueue.valid(text) || !intent.hasExtra("shopDone")) return
    val now = System.currentTimeMillis()
    if (staleTap(c, intent.getStringExtra("screenKey"), now)) return
    try { NodeWidgetShopping.tap(c, session.nodeId, text, intent.getBooleanExtra("shopDone", true), now) } catch (error: Exception) { notificationLog("widget_shop", error); return }
    render(c)
  }

  /** Feito or +10 min, from the widget or its window. Acts only on what was drawn: a changed screen or a tap within 700 ms of a change is dropped. */
  internal fun answer(c: Context, intent: Intent) {
    val session = NodeNativeSession.read(c) ?: return
    val id = intent.getStringExtra("reminderId") ?: return
    val action = intent.getStringExtra("answer") ?: return
    if (action !in setOf("done", "snooze") || intent.getStringExtra("scopeNodeId") != session.nodeId) return
    try { if (UUID.fromString(id).toString() != id) return } catch (_: Exception) { return }
    val revision = intent.getLongExtra("revision", -1); val generation = intent.getLongExtra("generation", -1)
    if (revision < 1 || generation < 0) return
    val now = System.currentTimeMillis()
    if (staleTap(c, intent.getStringExtra("screenKey"), now)) return
    val body = JSONObject().put("actionId", UUID.randomUUID().toString()).put("expectedRevision", revision).put("generation", generation).put("action", action).put("snoozeMinutes", 10)
    try { NodeReminderActions.enqueueUi(c, id, body, session.nodeId, notice = false) } catch (error: Exception) { notificationLog("widget_answer", error); return }
    NodeWidgetStore.update(c, session.nodeId) { NodeWidgetCopyRules.answered(it, id, generation, now) }
    render(c)
  }
}

class NodeWidgetProvider : AppWidgetProvider() {
  override fun onReceive(context: Context, intent: Intent) {
    when (intent.action) {
      NodeWidget.ACTION_TICK, Intent.ACTION_TIME_CHANGED, Intent.ACTION_TIMEZONE_CHANGED, Intent.ACTION_DATE_CHANGED, Intent.ACTION_BOOT_COMPLETED, Intent.ACTION_MY_PACKAGE_REPLACED -> NodeWidget.render(context)
      else -> super.onReceive(context, intent)
    }
  }
  override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
    NodeWidget.render(context); NodeWidget.schedulePeriodic(context); NodeWidget.onUnlock(context)
  }
  override fun onAppWidgetOptionsChanged(context: Context, manager: AppWidgetManager, id: Int, options: android.os.Bundle) = NodeWidget.render(context)
  override fun onEnabled(context: Context) = NodeWidget.onEnabled(context)
  override fun onDisabled(context: Context) = NodeWidget.onDisabled(context)
}

class NodeWidgetActionReceiver : BroadcastReceiver() {
  override fun onReceive(context: Context, intent: Intent) {
    try {
      when (intent.action) {
        NodeWidget.ACTION_ANSWER -> NodeWidget.answer(context.applicationContext, intent)
        NodeWidget.ACTION_SHOP -> NodeWidget.shop(context.applicationContext, intent)
      }
    } catch (error: Exception) { notificationLog("widget_answer", error) }
  }
}

class NodeWidgetFetchWorker(context: Context, params: WorkerParameters) : Worker(context, params) {
  override fun doWork(): Result = NodeWidget.fetch(applicationContext, runAttemptCount, inputData.getBoolean("again", false))
}

/** Three RemoteViews in one size map (Android 12+): the launcher picks the one that fits and changes it without waking the app. */
internal object NodeWidgetView {
  private val gold = Color.parseColor("#FFD27A"); private val accent = Color.parseColor("#91A9EE"); private val green = Color.parseColor("#7FE3B6")
  private val violet = Color.parseColor("#B9A8FF"); private val gray = Color.parseColor("#8A98B0")
  private val footBold = Color.parseColor("#DFE7FA")
  fun tone(t: WidgetTone) = when (t) { WidgetTone.GOLD -> gold; WidgetTone.ACCENT -> accent; WidgetTone.GREEN -> green; WidgetTone.VIOLET -> violet; WidgetTone.GRAY -> gray }

  fun build(c: Context, s: WidgetScreen, waiting: Int, nodeId: String?): RemoteViews {
    val sizes = linkedMapOf(SizeF(290f, 130f) to wide(c, s, waiting, nodeId), SizeF(170f, 130f) to mid(c, s, waiting, nodeId), SizeF(250f, 40f) to strip(c, s, waiting, nodeId))
    return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) RemoteViews(sizes) else sizes.values.first()
  }

  private fun label(s: WidgetScreen): CharSequence = "●  ${s.label.uppercase(pt)}"
  /** The list's label carries what the list footer would: a checklist uses the whole height, so "para enviar" and the age of the copy go up here. */
  private fun listLabel(s: WidgetScreen, waiting: Int, short: Boolean): CharSequence =
    "●  ${(if (short) s.label.replace("faltam ", "") else s.label).uppercase(pt)}" + listOfNotNull(s.stale.takeIf { !short }, if (waiting > 0) "$waiting para enviar" else null).joinToString("") { " · ${it.uppercase(pt)}" }
  private val cells = intArrayOf(R.id.w_s0, R.id.w_s1, R.id.w_s2, R.id.w_s3, R.id.w_s4, R.id.w_s5)
  private val muted = Color.parseColor("#7F8DAB"); private val ink = Color.parseColor("#EEF2FB")
  private val pt = Locale.forLanguageTag("pt-BR")
  private fun title(s: WidgetScreen): CharSequence =
    // Her lines are in regular weight in the sketch; the title is bold for everything else.
    if (s.isLine) SpannableStringBuilder(s.title).apply { setSpan(TypefaceSpan("sans-serif"), 0, length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE) } else s.title
  private fun footer(s: WidgetScreen, waiting: Int): CharSequence {
    val b = SpannableStringBuilder()
    s.footer?.let { f ->
      b.append(f.prefix); val at = b.length; b.append(f.bold)
      b.setSpan(StyleSpan(Typeface.BOLD), at, b.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE); b.setSpan(ForegroundColorSpan(footBold), at, b.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE); b.append(f.rest)
    } ?: (s.hint ?: s.stale)?.let { b.append(it) }
    if (waiting > 0) { if (b.isNotEmpty()) b.append(" · "); b.append("$waiting para enviar") }
    return b
  }
  private fun detail(s: WidgetScreen, waiting: Int): CharSequence {
    val parts = listOfNotNull(s.detail.ifBlank { null }, s.stale, if (waiting > 0) "$waiting para enviar" else null)
    return parts.joinToString(" · ").ifBlank { s.label }
  }

  /** An appointment in the calendar app. The address was checked when the copy was read; a phone with nothing to open it simply does nothing. */
  internal fun viewIntent(url: String): Intent = Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)

  private fun open(c: Context, tap: WidgetTap): PendingIntent {
    if (tap is WidgetTap.Link) return PendingIntent.getActivity(c, 0, viewIntent(tap.url), PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
    val intent = Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
    when (tap) {
      is WidgetTap.App, is WidgetTap.Link -> intent.setAction("com.aegis.node.widget.open")
      is WidgetTap.Reminder -> intent.setAction("com.aegis.node.open.${tap.id}").putExtra("reminderId", tap.id)
      is WidgetTap.Conversation -> { intent.setAction("com.aegis.node.conversation.widget.${tap.messageId ?: tap.conversationId}").putExtra("conversationId", tap.conversationId); tap.messageId?.let { intent.putExtra("messageId", it) } }
    }
    return PendingIntent.getActivity(c, 0, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
  }
  private fun activity(c: Context, cls: Class<*>) = PendingIntent.getActivity(c, 0, Intent(c, cls).setAction("com.aegis.node.widget.${cls.simpleName}"), PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
  /** The button carries the identifier, revision, generation and screen of what was drawn: it can never close something else. */
  internal fun answerIntent(c: Context, a: WidgetAnswer, action: String, nodeId: String?, screenKey: String?): PendingIntent = PendingIntent.getBroadcast(c, 0,
    Intent(c, NodeWidgetActionReceiver::class.java).setAction(NodeWidget.ACTION_ANSWER).setData(Uri.parse("aegis-widget://answer/${a.id}/${a.generation}/$action/${screenKey ?: "window"}"))
      .putExtra("reminderId", a.id).putExtra("revision", a.revision).putExtra("generation", a.generation).putExtra("answer", action).putExtra("scopeNodeId", nodeId).apply { if (screenKey != null) putExtra("screenKey", screenKey) },
    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

  private fun common(c: Context, rv: RemoteViews, s: WidgetScreen, nodeId: String?, detailText: CharSequence) {
    rv.setTextViewText(R.id.w_title, title(s)); rv.setTextViewText(R.id.w_detail, detailText)
    rv.setOnClickPendingIntent(android.R.id.background, open(c, s.tap))
    rv.setOnClickPendingIntent(R.id.w_mic, activity(c, NodeWidgetVoiceActivity::class.java))
    if (s.more > 0) {
      rv.setViewVisibility(R.id.w_more, android.view.View.VISIBLE); rv.setTextViewText(R.id.w_more, "+${s.more}")
      rv.setOnClickPendingIntent(R.id.w_more, activity(c, NodeWidgetListActivity::class.java)); rv.setContentDescription(R.id.w_more, "Mais ${s.more} coisas")
    } else rv.setViewVisibility(R.id.w_more, android.view.View.GONE)
    val a = s.answer
    if (a != null) {
      rv.setViewVisibility(R.id.w_done, android.view.View.VISIBLE); rv.setOnClickPendingIntent(R.id.w_done, answerIntent(c, a, "done", nodeId, s.key))
      rv.setContentDescription(R.id.w_done, "Feito: ${s.title}")
    } else rv.setViewVisibility(R.id.w_done, android.view.View.GONE)
  }

  /** A tick carries the item's full text and the state it asks for; like the buttons, it is tied to the screen it was drawn on. */
  internal fun shopIntent(c: Context, text: String, done: Boolean, nodeId: String?, screenKey: String): PendingIntent = PendingIntent.getBroadcast(c, 0,
    Intent(c, NodeWidgetActionReceiver::class.java).setAction(NodeWidget.ACTION_SHOP).setData(Uri.parse("aegis-widget://shop/${Uri.encode(text)}/$done/${Uri.encode(screenKey)}"))
      .putExtra("shopText", text).putExtra("shopDone", done).putExtra("scopeNodeId", nodeId).putExtra("screenKey", screenKey),
    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

  /** The checklist of the approved sketch: an open box and the name; a ticked one is filled and struck through. The grid shows what fits, the screen's label says how many are left. */
  private fun checklist(c: Context, rv: RemoteViews, s: WidgetScreen, nodeId: String?, count: Int) {
    rv.setViewVisibility(R.id.w_main, android.view.View.GONE); rv.setViewVisibility(R.id.w_bar, android.view.View.GONE); rv.setViewVisibility(R.id.w_shop, android.view.View.VISIBLE)
    for (i in 0 until count) {
      val item = s.shop.getOrNull(i)
      if (item == null) { rv.setViewVisibility(cells[i], android.view.View.GONE); continue }
      rv.setViewVisibility(cells[i], android.view.View.VISIBLE)
      rv.setTextViewText(cells[i], if (item.done) SpannableString(item.text).apply { setSpan(StrikethroughSpan(), 0, length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE) } else item.text)
      rv.setTextColor(cells[i], if (item.done) muted else ink)
      rv.setTextViewCompoundDrawablesRelative(cells[i], if (item.done) R.drawable.widget_box_on else R.drawable.widget_box, 0, 0, 0)
      rv.setContentDescription(cells[i], "${if (item.done) "Desmarcar" else "Marcar"}: ${item.text}")
      rv.setOnClickPendingIntent(cells[i], shopIntent(c, item.text, !item.done, nodeId, s.key))
    }
  }

  internal fun wide(c: Context, s: WidgetScreen, waiting: Int, nodeId: String?): RemoteViews = RemoteViews(c.packageName, R.layout.widget_wide).also { rv ->
    common(c, rv, s, nodeId, s.detail)
    rv.setTextViewText(R.id.w_label, if (s.shop.isEmpty()) label(s) else listLabel(s, waiting, short = false)); rv.setTextColor(R.id.w_label, tone(s.tone))
    if (s.shop.isNotEmpty()) checklist(c, rv, s, nodeId, 6)
    rv.setTextViewText(R.id.w_foot, if (s.answer != null && waiting == 0) "" else footer(s, waiting))
    val snooze = s.snooze && s.answer != null
    rv.setViewVisibility(R.id.w_snooze, if (snooze) android.view.View.VISIBLE else android.view.View.GONE)
    if (snooze) { rv.setOnClickPendingIntent(R.id.w_snooze, answerIntent(c, s.answer!!, "snooze", nodeId, s.key)); rv.setContentDescription(R.id.w_snooze, "Adiar 10 minutos: ${s.title}") }
  }

  internal fun mid(c: Context, s: WidgetScreen, waiting: Int, nodeId: String?): RemoteViews = RemoteViews(c.packageName, R.layout.widget_mid).also { rv ->
    common(c, rv, s, nodeId, s.detail)
    rv.setTextViewText(R.id.w_label, if (s.shop.isEmpty()) label(s) else listLabel(s, waiting, short = true)); rv.setTextColor(R.id.w_label, tone(s.tone))
    if (s.shop.isNotEmpty()) checklist(c, rv, s, nodeId, 4)
    rv.setTextViewText(R.id.w_foot, if (waiting > 0) "$waiting para enviar" else s.stale ?: "")
  }

  internal fun strip(c: Context, s: WidgetScreen, waiting: Int, nodeId: String?): RemoteViews = RemoteViews(c.packageName, R.layout.widget_strip).also { rv ->
    common(c, rv, s, nodeId, detail(s, waiting))
  }
}
