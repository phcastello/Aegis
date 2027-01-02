package com.aegis.node

import android.app.Activity
import android.content.Intent
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.View
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView

/** The small window behind "+N": what the widget did not have room for, with the same action on each row. Tap outside closes it. */
class NodeWidgetListActivity : Activity() {
  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    setFinishOnTouchOutside(true)
  }
  override fun onResume() {
    super.onResume()
    setContentView(content())
  }
  private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
  private fun text(value: String, size: Float, color: String, bold: Boolean = false) = TextView(this).apply {
    text = value; textSize = size; setTextColor(Color.parseColor(color)); if (bold) setTypeface(typeface, android.graphics.Typeface.BOLD)
  }
  private fun content(): View {
    val (screen, _) = NodeWidget.screen(this)
    val nodeId = NodeNativeSession.read(this)?.nodeId
    val column = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(18), dp(20), dp(8)) }
    fun group(name: String, rows: List<WidgetRow>) {
      if (rows.isEmpty()) return
      column.addView(text(name.uppercase(), 11f, "#91A9EE", true).apply { letterSpacing = 0.09f; setPadding(0, dp(14), 0, dp(4)) })
      rows.forEach { row ->
        val line = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; minimumHeight = dp(48) }
        val words = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        words.addView(text(row.title, 16f, "#EEF2FB", true)); if (row.detail.isNotBlank()) words.addView(text(row.detail, 13f, "#B4C0DA"))
        line.addView(words, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        row.answer?.let { a ->
          line.addView(text("Feito", 13f, "#18223A", true).apply {
            gravity = Gravity.CENTER; setPadding(dp(16), dp(8), dp(16), dp(8)); minimumHeight = dp(48); contentDescription = "Feito: ${row.title}"
            background = GradientDrawable().apply { setColor(Color.parseColor("#91A9EE")); cornerRadius = dp(99).toFloat() }
            setOnClickListener {
              sendBroadcast(Intent(this@NodeWidgetListActivity, NodeWidgetActionReceiver::class.java).setAction(NodeWidget.ACTION_ANSWER)
                .putExtra("reminderId", a.id).putExtra("revision", a.revision).putExtra("generation", a.generation).putExtra("answer", "done").putExtra("scopeNodeId", nodeId))
              // The receiver runs after this tap; draw the window again once it had time to hide the row.
              it.postDelayed({ if (!isFinishing) recreate() }, 400)
            }
          })
        }
        line.setOnClickListener {
          (row.tap as? WidgetTap.Link)?.let { link ->
            try { startActivity(NodeWidgetView.viewIntent(link.url)) } catch (_: android.content.ActivityNotFoundException) { /* nothing opens it here */ }
            finish(); return@setOnClickListener
          }
          val open = Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
          (row.tap as? WidgetTap.Reminder)?.let { open.putExtra("reminderId", it.id) }
          (row.tap as? WidgetTap.Conversation)?.let { open.putExtra("conversationId", it.conversationId); it.messageId?.let { m -> open.putExtra("messageId", m) } }
          startActivity(open); finish()
        }
        column.addView(line)
      }
    }
    group("Agora", screen.now); group("Próximas 24 horas", screen.soon); group("Sem horário", screen.untimed)
    column.addView(text("Abrir Lembretes", 14f, "#91A9EE", true).apply {
      gravity = Gravity.CENTER; minimumHeight = dp(48); setOnClickListener { startActivity(Intent(this@NodeWidgetListActivity, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)); finish() }
    })
    return ScrollView(this).apply { setBackgroundColor(Color.parseColor("#172132")); addView(column) }
  }
}

/** The microphone: transparent, decides and closes. An activity (not a background notice) so Android counts the app as visible when it opens the microphone. */
class NodeWidgetVoiceActivity : Activity() {
  private val handler = Handler(Looper.getMainLooper())
  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    val prefs = getSharedPreferences("aegis-widget-state", MODE_PRIVATE)
    val now = android.os.SystemClock.elapsedRealtime()
    // Two taps within a second are one.
    if (now - prefs.getLong("voiceTap", -TWICE_MS) < TWICE_MS) { finish(); return }
    prefs.edit().putLong("voiceTap", now).apply()
    attempt(now)
  }
  /** Hands-free ready: open her panel, listening. The app just woke: wait up to 1.5 s for the service. Anything else: open the app already recording. */
  private fun attempt(since: Long) {
    if (NodeVoiceInteractionService.current?.launchFromWidget() == true) { finish(); return }
    if (android.os.SystemClock.elapsedRealtime() - since < WAIT_MS && NodeVoiceInteractionService.current == null && NodeNativeSession.read(this) != null && handsFreeExpected()) {
      handler.postDelayed({ attempt(since) }, 100); return
    }
    startActivity(Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP).setAction("com.aegis.node.widget.voice").putExtra("widgetVoice", true))
    finish()
  }
  private fun handsFreeExpected(): Boolean = runCatching { getSystemService(android.app.role.RoleManager::class.java)?.isRoleHeld(android.app.role.RoleManager.ROLE_ASSISTANT) == true }.getOrDefault(false)
  override fun onDestroy() { handler.removeCallbacksAndMessages(null); super.onDestroy() }
  private companion object { const val TWICE_MS = 1000L; const val WAIT_MS = 1500L }
}
