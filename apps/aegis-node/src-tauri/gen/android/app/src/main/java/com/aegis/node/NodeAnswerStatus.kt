package com.aegis.node

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.SystemClock
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import java.util.UUID

/** One silent, ongoing notification for "the Aegis is working on an answer", fed by push whatever node asked. */
object NodeAnswerStatus {
  const val CHANNEL = "aegis_answer_status"
  private const val TAG = "answer-status"
  private const val ID = 4217
  private val lock = Any()
  private val keys = setOf("nodeId", "type", "version", "commandId", "expiresAt", "input")
  private val inputKeys = setOf("workId", "conversationId", "phase", "seq", "until")
  @Volatile private var viewing: String? = null

  private fun model(context: Context) = AnswerStatusModel({ System.currentTimeMillis() }, { SystemClock.elapsedRealtime() })
    .also { it.decode(NodeNativeNotifications.prefs(context).getString("answerStatus", "") ?: "") }

  private fun uuid(value: String) = require(UUID.fromString(value).toString() == value && value != "00000000-0000-0000-0000-000000000000")

  /** Strict parse; anything unexpected is dropped, so an old or forged message does no harm. */
  fun fromPush(context: Context, data: Map<String, String>, bound: String) {
    require(data.keys == keys && data["version"] == "1" && data["nodeId"] == bound)
    uuid(data.getValue("commandId"))
    val expiry = NodeNotificationPayload.expiryEpochSecond(data.getValue("expiresAt"))
    if (expiry <= System.currentTimeMillis() / 1000) return
    val input = org.json.JSONObject(data.getValue("input"))
    require(input.keys().asSequence().toSet() == inputKeys)
    val work = input.getString("workId"); val conversation = input.getString("conversationId")
    uuid(work); uuid(conversation)
    val until = input.getLong("until")
    require(until <= System.currentTimeMillis() + 6 * 3_600_000L)
    synchronized(lock) {
      val model = model(context)
      val ready = model.receive(work, conversation, input.getString("phase"), input.getLong("seq"), until, viewing)
      save(context, model)
      render(context, model)
      if (ready != null) showReady(context, work, ready)
    }
  }

  /** Hands-free spoke this answer on this phone: the phone knows it, so no "ready" notice (shown or still to come) for it. */
  fun heard(context: Context, work: String, conversation: String) = synchronized(lock) {
    runCatching { uuid(work); uuid(conversation) }.onFailure { return@synchronized }
    val model = model(context)
    model.receive(work, conversation, "spoken", Long.MAX_VALUE, 0, null)
    save(context, model); render(context, model)
    NotificationManagerCompat.from(context).cancel("answer-ready:$work", ID + 1)
  }

  /** The app tells which conversation is open (null when none or not on screen) and, optionally, the server's list. */
  fun view(context: Context, conversationId: String?, active: Set<String>?) = synchronized(lock) {
    viewing = conversationId?.takeIf { runCatching { uuid(it) }.isSuccess }
    val model = model(context)
    if (active != null) model.reconcile(active)
    save(context, model); render(context, model)
  }

  private fun save(context: Context, model: AnswerStatusModel) { NodeNativeNotifications.prefs(context).edit().putString("answerStatus", model.encode()).apply() }

  private fun allowed(context: Context): Boolean {
    if (!NodeNativeNotifications.granted(context)) return false
    if (Build.VERSION.SDK_INT >= 26) {
      val manager = context.getSystemService(NotificationManager::class.java)
      if (manager.getNotificationChannel(CHANNEL) == null) manager.createNotificationChannel(NotificationChannel(CHANNEL, "Resposta em andamento", NotificationManager.IMPORTANCE_LOW).apply {
        setSound(null, null); enableVibration(false); setShowBadge(false); lockscreenVisibility = android.app.Notification.VISIBILITY_PRIVATE
      })
      if (manager.getNotificationChannel(CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE) return false
    }
    return true
  }

  private fun open(context: Context, conversation: String?, salt: String): PendingIntent {
    val intent = Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
      .setAction("com.aegis.node.answer.$salt")
    if (conversation != null) intent.putExtra("conversationId", conversation)
    return PendingIntent.getActivity(context, 0, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
  }

  private fun builder(context: Context, text: String) = NotificationCompat.Builder(context, CHANNEL).setSmallIcon(R.drawable.ic_node_notification)
    .setContentTitle("Aegis").setContentText(text).setSilent(true).setOnlyAlertOnce(true).setPriority(NotificationCompat.PRIORITY_LOW)
    .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
    .setPublicVersion(NotificationCompat.Builder(context, CHANNEL).setSmallIcon(R.drawable.ic_node_notification).setContentTitle("Aegis").build())

  private fun render(context: Context, model: AnswerStatusModel) {
    val manager = NotificationManagerCompat.from(context)
    val shown = model.shown(viewing)
    if (shown == null || !allowed(context)) { manager.cancel(TAG, ID); return }
    val text = if (shown.count > 1) "A Aegis está preparando ${shown.count} respostas"
      else if (shown.researching) "A Aegis está pesquisando" else "A Aegis está preparando a resposta"
    // Android 14 lets the owner swipe an ongoing notification away; the app only asks for it to stay.
    val notification = builder(context, text).setOngoing(true).setCategory(NotificationCompat.CATEGORY_PROGRESS).setProgress(0, 0, true)
      .setShowWhen(false).setTimeoutAfter(shown.timeoutMs.coerceAtLeast(1)).setContentIntent(open(context, shown.conversationId, "status")).build()
    try { manager.notify(TAG, ID, notification) } catch (_: SecurityException) { }
  }

  private fun showReady(context: Context, work: String, conversation: String) {
    if (!allowed(context)) return
    val notification = builder(context, "A resposta está pronta").setAutoCancel(true).setCategory(NotificationCompat.CATEGORY_STATUS)
      .setContentIntent(open(context, conversation, "ready.$work")).build()
    // The work id is the tag: a repeat of the same answer replaces, never adds.
    try { NotificationManagerCompat.from(context).notify("answer-ready:$work", ID + 1, notification) } catch (_: SecurityException) { }
  }
}
