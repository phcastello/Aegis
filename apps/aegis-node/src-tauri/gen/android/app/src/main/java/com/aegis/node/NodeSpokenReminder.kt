package com.aegis.node

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.media.AudioAttributes
import android.media.AudioManager
import android.os.Build
import android.os.SystemClock
import androidx.core.app.NotificationCompat
import org.json.JSONObject
import java.util.UUID

/** What the phone itself can see before it makes any sound. */
internal data class SpokenDeviceState(
  val enabled: Boolean, val ringerNormal: Boolean, val interruptionsAllowed: Boolean,
  val inCall: Boolean, val handsFreeOpen: Boolean,
)

/** The phone's own gates, as the reason codes the server already stores (plus in_call and hands_free_open). */
internal fun spokenBlockReason(state: SpokenDeviceState): String? = when {
  !state.enabled -> "spoken_off"
  state.inCall -> "in_call"
  state.handsFreeOpen -> "hands_free_open"
  !state.interruptionsAllowed -> "do_not_disturb"
  !state.ringerNormal -> "output_muted"
  else -> null
}

internal enum class SpokenRoute { Service, Screen, Visual }

/** Order from the approved spec: foreground service, then the woken screen, then only the visual notification. */
internal fun nextSpokenRoute(tried: SpokenRoute?, fullScreenAllowed: Boolean): SpokenRoute = when (tried) {
  null -> SpokenRoute.Service
  SpokenRoute.Service -> if (fullScreenAllowed) SpokenRoute.Screen else SpokenRoute.Visual
  else -> SpokenRoute.Visual
}

// The server's election closes 6 s after the reminder fires; a computer in use registers during that window and wins.
internal const val SPOKEN_CLAIM_AFTER_MILLIS = 7_000L
internal const val SPOKEN_GIVE_UP_MILLIS = 12_000L
internal fun spokenClaimDelay(ageMillis: Long): Long = (SPOKEN_CLAIM_AFTER_MILLIS - ageMillis).coerceIn(0L, SPOKEN_CLAIM_AFTER_MILLIS)

/** A refused audio focus is the platform blocking background sound; anything else is a failed playback. */
internal fun spokenFailureReason(error: Throwable): String =
  generateSequence(error) { it.cause }.take(8).any { it.message?.contains("audio_focus_unavailable") == true }
    .let { if (it) "background_blocked" else "playback_failed" }

internal class SpokenAttempt(val messageId: String?, val error: Exception?)

/** The existing push, home observation, claim, speech download and failure report, run without the app on screen. */
object NodeSpokenReminder {
  @Volatile internal var appResumed = false
  private const val CLAIM = "/api/nodes/reminders/spoken-claim"
  private const val SERVICE_CHANNEL = "aegis_spoken"
  private const val SCREEN_CHANNEL = "aegis_spoken_screen"
  private fun prefs(context: Context) = context.getSharedPreferences("aegis-spoken-v1", Context.MODE_PRIVATE)
  fun enabled(context: Context) = prefs(context).getBoolean("enabled", false)

  private fun fullScreenAllowed(context: Context) =
    Build.VERSION.SDK_INT < 34 || context.getSystemService(NotificationManager::class.java).canUseFullScreenIntent()

  fun preference(context: Context, enabled: Boolean?): JSONObject {
    val configured = prefs(context).contains("enabled")
    if (enabled != null) check(prefs(context).edit().putBoolean("enabled", enabled).commit())
    return JSONObject().put("enabled", enabled(context)).put("configured", configured || enabled != null)
      .put("fullScreenAllowed", fullScreenAllowed(context))
  }

  internal fun gate(context: Context): String? = runCatching {
    val audio = context.getSystemService(AudioManager::class.java)
    val filter = context.getSystemService(NotificationManager::class.java).currentInterruptionFilter
    spokenBlockReason(SpokenDeviceState(
      enabled = enabled(context),
      ringerNormal = audio.ringerMode == AudioManager.RINGER_MODE_NORMAL,
      interruptionsAllowed = filter == NotificationManager.INTERRUPTION_FILTER_ALL || filter == NotificationManager.INTERRUPTION_FILTER_UNKNOWN,
      // Ringing, a call, or a VoIP call or hands-free capture all leave the audio mode.
      inCall = audio.mode != AudioManager.MODE_NORMAL,
      handsFreeOpen = NodeHandsFree.conversationOpen(),
    ))
  }.getOrDefault("output_unavailable")

  private fun background(block: () -> Unit) = Thread(block, "AegisSpokenReminder").apply { isDaemon = true; start() }

  internal fun report(context: Context, scope: String, reason: String, messageId: String?) {
    runCatching {
      val body = JSONObject().put("reason", reason).apply { if (messageId != null) put("messageId", messageId) }
      NodeNativeSession.call(context, "POST", "/api/nodes/reminders/spoken-report", body, expectedScope = scope,
        connectTimeoutMillis = 3_000, readTimeoutMillis = 4_000)
    }
  }

  /** Called right after the visual notification, still inside the high-priority push. */
  fun begin(context: Context, scope: String, reminderId: String) {
    // The open app already runs this election through its own screen.
    if (!enabled(context) || appResumed) return
    val requestedAt = SystemClock.elapsedRealtime()
    gate(context)?.let { reason -> background { report(context, scope, reason, null) }; return }
    try {
      context.startForegroundService(Intent(context, NodeSpokenReminderService::class.java)
        .putExtra("scope", scope).putExtra("reminderId", reminderId).putExtra("requestedAt", requestedAt))
    } catch (_: Exception) {
      escalate(context, scope, reminderId, requestedAt, null, null)
    }
  }

  /** The foreground service could not start or could not play: wake the screen if allowed, else leave the visual notice. */
  internal fun escalate(context: Context, scope: String, reminderId: String, requestedAt: Long, messageId: String?, error: Exception?) {
    if (nextSpokenRoute(SpokenRoute.Service, fullScreenAllowed(context)) == SpokenRoute.Screen &&
      runCatching { showScreen(context, scope, reminderId, requestedAt, messageId) }.isSuccess) return
    background { report(context, scope, if (error != null) spokenFailureReason(error) else "background_blocked", messageId) }
  }

  private fun showScreen(context: Context, scope: String, reminderId: String, requestedAt: Long, messageId: String?) {
    val manager = context.getSystemService(NotificationManager::class.java)
    if (Build.VERSION.SDK_INT >= 26 && manager.getNotificationChannel(SCREEN_CHANNEL) == null)
      manager.createNotificationChannel(NotificationChannel(SCREEN_CHANNEL, "Lembrete falado", NotificationManager.IMPORTANCE_HIGH))
    val open = PendingIntent.getActivity(context, 0, Intent(context, NodeSpokenReminderActivity::class.java)
      .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK).putExtra("scope", scope).putExtra("reminderId", reminderId)
      .putExtra("requestedAt", requestedAt).apply { if (messageId != null) putExtra("messageId", messageId) },
      PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
    // Only "Lembrete": the private text never reaches the lock screen from this notification.
    val notification = NotificationCompat.Builder(context, SCREEN_CHANNEL).setSmallIcon(R.drawable.ic_node_notification)
      .setContentTitle("Lembrete").setCategory(NotificationCompat.CATEGORY_ALARM).setPriority(NotificationCompat.PRIORITY_HIGH)
      .setVisibility(NotificationCompat.VISIBILITY_PUBLIC).setAutoCancel(true).setTimeoutAfter(60_000)
      .setContentIntent(open).setFullScreenIntent(open, true).build()
    manager.notify("spoken:$reminderId", 2, notification)
  }

  internal fun serviceNotification(context: Context): Notification {
    val manager = context.getSystemService(NotificationManager::class.java)
    if (Build.VERSION.SDK_INT >= 26 && manager.getNotificationChannel(SERVICE_CHANNEL) == null)
      manager.createNotificationChannel(NotificationChannel(SERVICE_CHANNEL, "Lembretes falados", NotificationManager.IMPORTANCE_LOW))
    return NotificationCompat.Builder(context, SERVICE_CHANNEL).setSmallIcon(R.drawable.ic_node_notification)
      .setContentTitle("Lembrete").setVisibility(NotificationCompat.VISIBILITY_PUBLIC).setOngoing(true).build()
  }

  /** Waits for the election, applies the gates again, claims (unless already claimed) and speaks. A failure keeps the claim. */
  internal fun attempt(context: Context, scope: String, requestedAt: Long, claimed: String?): SpokenAttempt {
    try {
      if (claimed == null) Thread.sleep(spokenClaimDelay(SystemClock.elapsedRealtime() - requestedAt))
      gate(context)?.let { report(context, scope, it, claimed); return SpokenAttempt(null, null) }
      val id = claimed ?: claim(context, scope, requestedAt) ?: return SpokenAttempt(null, null)
      return try { speak(context, id); SpokenAttempt(id, null) } catch (error: Exception) { SpokenAttempt(id, error) }
    } catch (_: Exception) {
      // No claim happened: the visual notification stands and the server keeps its own reason.
      return SpokenAttempt(null, null)
    }
  }

  private fun claim(context: Context, scope: String, requestedAt: Long): String? {
    var reported = false
    while (SystemClock.elapsedRealtime() - requestedAt <= SPOKEN_GIVE_UP_MILLIS) {
      // The first call registers this phone as a candidate; a computer in use outranks it on the server.
      val body = if (reported) JSONObject().put("useReportedActivity", true)
        else JSONObject().put("idleMilliseconds", 0).put("privateAudio", false)
      val answer = NodeNativeSession.call(context, "POST", CLAIM, body, expectedScope = scope, connectTimeoutMillis = 3_000, readTimeoutMillis = 4_000)
      reported = true
      val id = answer.optString("messageId", "")
      if (id.isNotEmpty()) {
        if (answer.optBoolean("requiresPrivateAudio", true)) { report(context, scope, "private_audio_required", id); return null }
        return id
      }
      Thread.sleep(1_500)
    }
    return null
  }

  internal fun speak(context: Context, messageId: String) {
    val app = context.applicationContext
    // USAGE_ALARM ignores the silent switch, which is why the gates above run first.
    val attributes = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM).setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build()
    val player = HandsFreePlayback(app, attributes)
    try {
      NodeHandsFreeBackend(app).speakExisting(UUID.randomUUID().toString(), messageId, UUID.randomUUID().toString(), player.openStream { true })
    } finally { player.cancel() }
  }

  /** "Testar agora": the same gates and the same playback as a due reminder, with a released test sentence. */
  fun test(context: Context): JSONObject {
    fun result(reason: String?) = JSONObject().put("ok", reason == null).put("reason", reason ?: JSONObject.NULL)
    val scope = NodeNativeSession.read(context)?.nodeId ?: return result("not_paired")
    gate(context)?.let { report(context, scope, it, null); return result(it) }
    val test = try {
      NodeNativeSession.call(context, "POST", "/api/nodes/reminders/spoken-test", JSONObject(), expectedScope = scope)
    } catch (_: Exception) { return result("server_unavailable") }
    if (test.optString("reason", "") == "no_reference_phone") return result("no_reference_phone")
    val id = test.optString("messageId", "").ifEmpty { return result("server_unavailable") }
    return try { speak(context, id); result(null) }
    catch (error: Exception) { spokenFailureReason(error).let { report(context, scope, it, id); result(it) } }
  }
}
