package com.aegis.node

import android.app.KeyguardManager
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.hardware.display.DisplayManager
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.view.Display
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import org.json.JSONObject
import java.util.UUID

/** The reference phone samples its current unlocked session only when a reminder arrives. */
internal object NodeReminderSpeech {
    private const val ENABLED = "enabled"
    private fun prefs(context: Context) = context.getSharedPreferences("aegis-spoken-reminders-v1", Context.MODE_PRIVATE)

    fun preference(context: Context, payload: JSONObject): JSONObject {
        val prefs = prefs(context)
        if (payload.has(ENABLED)) {
            val enabled = payload.get(ENABLED)
            require(enabled is Boolean)
            check(prefs.edit().putBoolean(ENABLED, enabled).commit())
        }
        return JSONObject().put("enabled", prefs.getBoolean(ENABLED, false)).put("configured", prefs.contains(ENABLED))
    }

    fun ready(context: Context): Boolean = runCatching {
        if (!prefs(context).getBoolean(ENABLED, false)) return false
        val keyguard = context.getSystemService(KeyguardManager::class.java)
        val power = context.getSystemService(PowerManager::class.java)
        val display = context.getSystemService(DisplayManager::class.java).getDisplay(Display.DEFAULT_DISPLAY)
        if (!activeSession(power.isInteractive, display?.state == Display.STATE_ON, keyguard.isKeyguardLocked, keyguard.isDeviceLocked))
            return false
        val notifications = context.getSystemService(NotificationManager::class.java)
        val audio = context.getSystemService(AudioManager::class.java)
        val channelAudible = Build.VERSION.SDK_INT < 26 || notifications.getNotificationChannel(NodeNativeNotifications.CHANNEL)
            ?.let { it.importance >= NotificationManager.IMPORTANCE_DEFAULT && it.sound != null } == true
        return NodeNativeNotifications.granted(context) && channelAudible &&
            notifications.currentInterruptionFilter == NotificationManager.INTERRUPTION_FILTER_ALL &&
            audio.mode == AudioManager.MODE_NORMAL && audio.ringerMode == AudioManager.RINGER_MODE_NORMAL &&
            !audio.isStreamMute(AudioManager.STREAM_MUSIC) && audio.getStreamVolume(AudioManager.STREAM_MUSIC) > 0 &&
            NodeHomeNetwork.canSpeak(context)
    }.getOrDefault(false)

    internal fun activeSession(interactive: Boolean, displayOn: Boolean, keyguardLocked: Boolean, deviceLocked: Boolean) =
        interactive && displayOn && !keyguardLocked && !deviceLocked

    // The positive observation is current at sampling. The server ages it and ranks eligible desktops first.
    fun activity(): JSONObject = JSONObject().put("idleMilliseconds", 0).put("privateAudio", false)

    fun startIfEligible(context: Context, scope: String) {
        if (!ready(context)) return
        val intent = Intent(context, NodeReminderSpeechService::class.java)
            .putExtra("scope", scope).putExtra("observedAt", SystemClock.elapsedRealtime())
        runCatching { ContextCompat.startForegroundService(context, intent) }
            .onFailure { notificationLog("reminder_speech_start", it) }
    }
}

/** Short-lived media service. Android 15+ requires foreground status to obtain audio focus under another app. */
class NodeReminderSpeechService : Service() {
    private val main = Handler(Looper.getMainLooper())
    @Volatile private var closed = false
    @Volatile private var backend: NodeHandsFreeBackend? = null
    private var worker: Thread? = null
    private var latestStart = 0

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        latestStart = startId
        if (worker != null) return START_NOT_STICKY
        val scope = intent?.getStringExtra("scope")
        val observedAt = intent?.getLongExtra("observedAt", -1) ?: -1
        try {
            val manager = getSystemService(NotificationManager::class.java)
            val channel = "aegis_reminder_playback"
            if (Build.VERSION.SDK_INT >= 26)
                manager.createNotificationChannel(NotificationChannel(channel, "Reprodução de lembrete", NotificationManager.IMPORTANCE_LOW))
            val notification = NotificationCompat.Builder(this, channel).setSmallIcon(R.drawable.ic_node_notification)
                .setContentTitle("Aegis").setContentText("Lembrete falado").setSilent(true)
                .setVisibility(NotificationCompat.VISIBILITY_SECRET).setOnlyAlertOnce(true).setOngoing(true).build()
            if (Build.VERSION.SDK_INT >= 29) startForeground(25061, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK)
            else startForeground(25061, notification)
        } catch (error: RuntimeException) {
            notificationLog("reminder_speech_foreground", error)
            stopSelf(startId)
            return START_NOT_STICKY
        }
        if (scope == null || observedAt < 0) { stopSelf(startId); return START_NOT_STICKY }
        worker = Thread({
            try { deliver(scope, observedAt) } catch (_: InterruptedException) {
                Thread.currentThread().interrupt()
            } catch (error: Exception) {
                notificationLog("reminder_speech_delivery", error)
            } finally {
                main.post { worker = null; if (!closed) stopSelf(latestStart) }
            }
        }, "AegisReminderSpeech").also { it.start() }
        return START_NOT_STICKY
    }

    private fun deliver(scope: String, observedAt: Long) {
        val session = NodeNativeSession.read(this)?.takeIf { it.nodeId == scope } ?: return
        val runtime = NodeHandsFree.runtime(this)
        deliverDaytimeReminder(
            now = SystemClock::elapsedRealtime, observedAt = observedAt,
            ready = { !closed && NodeReminderSpeech.ready(this) && runtime.reminderPlaybackAvailable() &&
                NodeNativeSession.read(this) == session },
            opportunity = {
                NodeNativeSession.call(this, "GET", "/api/nodes/reminders/spoken-opportunity", expectedScope = scope,
                    connectTimeoutMillis = 2000, readTimeoutMillis = 2500).opt("requiresPrivateAudio") as? Boolean
            },
            claim = { reported ->
                val body = if (reported) JSONObject().put("useReportedActivity", true) else NodeReminderSpeech.activity()
                NodeNativeSession.call(this, "POST", "/api/nodes/reminders/spoken-claim", body, expectedScope = scope,
                    connectTimeoutMillis = 2000, readTimeoutMillis = 2500).takeIf { it.opt("requiresPrivateAudio") == false }
            },
            wait = Thread::sleep
        ) { notice -> playClaim(session, runtime, notice) }
    }

    private fun playClaim(session: NodeNativeSession.Session, runtime: HandsFreeRuntime, notice: JSONObject) {
        val lease = runtime.acquireReminderPlayback() ?: return
        val player = HandsFreePlayback(this)
        val startedFocused = MainActivity.reminderWindowFocused()
        try {
            val speech = NodeHandsFreeBackend(
                readSession = { NodeNativeSession.read(this)?.takeIf { it == session } }, ttsDeadlineMilliseconds = 38_000)
            backend = speech
            if (closed) return
            var lastCheck = -1L
            val sink = player.openStream {
                val now = SystemClock.elapsedRealtime()
                !closed && lease.isCurrent() && (lastCheck >= 0 && now - lastCheck < 750 ||
                    NodeReminderSpeech.ready(this).also { if (it) lastCheck = now })
            }
            speech.speakExisting(UUID.randomUUID().toString(), notice.getString("messageId"), UUID.randomUUID().toString(), sink)
            if (closed || !lease.isCurrent()) return
        } finally {
            backend = null
            try { player.cancel() } finally { lease.close() }
        }
        MainActivity.reminderSpoken(session.nodeId, notice, startedFocused)
    }

    override fun onDestroy() {
        closed = true
        backend?.requestCancellation()
        worker?.interrupt()
        stopForeground(STOP_FOREGROUND_REMOVE)
        super.onDestroy()
    }
}

/** Wait only within this occurrence. A late home observation can arrive after the visual FCM notification. */
internal fun <T> deliverDaytimeReminder(now: () -> Long, observedAt: Long, ready: () -> Boolean,
    opportunity: () -> Boolean?, claim: (Boolean) -> T?, wait: (Long) -> Unit, play: (T) -> Unit) {
    var reported = false
    var homeSince: Long? = null
    while (now() - observedAt in 0L..18_000L && ready()) {
        when (opportunity()) {
            true -> return
            false -> {
                // The phone supplies the first home observation. Let desktops answer its
                // broadcast even when a slow push arrived after the server election opened.
                val since = homeSince ?: now().also { homeSince = it }
                if (now() - since >= 3000L) {
                    if (now() - observedAt !in 0L..18_000L || !ready()) return
                    claim(reported)?.let { if (ready()) play(it); return }
                    reported = true
                }
            }
            null -> if (homeSince != null) return
        }
        wait(1500L)
    }
}
