package com.aegis.node

import android.app.Activity
import android.os.Bundle
import android.view.Gravity
import android.view.WindowManager
import android.widget.TextView

/** Woken by the full-screen notice. It shows only "Lembrete" and speaks from a visible screen. */
class NodeSpokenReminderActivity : Activity() {
  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    setContentView(TextView(this).apply { text = "Lembrete"; textSize = 32f; gravity = Gravity.CENTER })
    val scope = intent.getStringExtra("scope")
    val reminderId = intent.getStringExtra("reminderId")
    val requestedAt = intent.getLongExtra("requestedAt", -1L)
    val claimed = intent.getStringExtra("messageId")
    if (scope == null || reminderId == null || requestedAt < 0) { finish(); return }
    val context = applicationContext
    Thread({
      try {
        val result = NodeSpokenReminder.attempt(context, scope, requestedAt, claimed)
        // Last route: the claim is released and the visual notification stays.
        if (result.error != null && result.messageId != null)
          NodeSpokenReminder.report(context, scope, spokenFailureReason(result.error), result.messageId)
      } finally { runOnUiThread { finish() } }
    }, "AegisSpokenReminderScreen").apply { isDaemon = true; start() }
  }
}
