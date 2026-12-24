package com.aegis.node

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.PowerManager

/** Holds the process awake and eligible to play while one reminder is spoken, then stops. */
class NodeSpokenReminderService : Service() {
  override fun onBind(intent: Intent?): IBinder? = null
  override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
    val scope = intent?.getStringExtra("scope")
    val reminderId = intent?.getStringExtra("reminderId")
    val requestedAt = intent?.getLongExtra("requestedAt", -1L) ?: -1L
    if (scope == null || reminderId == null || requestedAt < 0) { stopSelf(); return START_NOT_STICKY }
    try {
      val notification = NodeSpokenReminder.serviceNotification(this)
      if (Build.VERSION.SDK_INT >= 29) startForeground(1, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK)
      else startForeground(1, notification)
    } catch (_: Exception) {
      NodeSpokenReminder.escalate(this, scope, reminderId, requestedAt, null, null)
      stopSelf(); return START_NOT_STICKY
    }
    // Waiting for the election takes seconds with the screen off.
    val lock = getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "aegis:spoken")
    lock.acquire(40_000)
    val context: Context = applicationContext
    Thread({
      try {
        val result = NodeSpokenReminder.attempt(context, scope, requestedAt, null)
        if (result.error != null) NodeSpokenReminder.escalate(context, scope, reminderId, requestedAt, result.messageId, result.error)
      } finally {
        if (lock.isHeld) lock.release()
        stopSelf(startId)
      }
    }, "AegisSpokenReminderService").apply { isDaemon = true; start() }
    return START_NOT_STICKY
  }
}
