package com.aegis.node

import android.appwidget.AppWidgetHost
import android.appwidget.AppWidgetHostView
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProviderInfo
import android.content.ComponentName
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.content.IntentSender
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.os.Build
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import android.util.SizeF
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.RemoteViews
import android.widget.TextView
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.work.WorkManager
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import java.security.KeyStore
import java.time.ZoneId
import java.time.ZonedDateTime
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import kotlin.math.roundToInt

/**
 * The real widget on a real AppWidgetHost (Android 12+ emulator, debug instrumentation only: it reads the app's own classes).
 * Invented data for every state goes through the widget's own state rules and RemoteViews, in the three sizes; each one is saved as a PNG
 * on black in the app's external files folder, which the framework script pulls and the workflow uploads. Someone has to look at them.
 * The real system path covers add, resize, Feito and remove (nothing scheduled afterwards). Nothing here leaves the emulator.
 */
@RunWith(AndroidJUnit4::class)
class NodeWidgetFrameworkTest {
  private val instrumentation = InstrumentationRegistry.getInstrumentation()
  private val context: Context = instrumentation.targetContext
  private val manager = AppWidgetManager.getInstance(context)
  private val provider = ComponentName(context, NodeWidgetProvider::class.java)
  private val host = AppWidgetHost(context, 0x41E6)
  private val shots = File(context.getExternalFilesDir(null), "widget-shots")
  private var widgetId = 0
  private var reminderId: String? = null
  private var saved: SavedSession? = null

  private val zone = ZoneId.of("America/Sao_Paulo")
  private fun at(day: Int, hour: Int, minute: Int = 0) = ZonedDateTime.of(2027, 1, day, hour, minute, 0, 0, zone).toInstant().toEpochMilli()
  private fun id() = UUID.randomUUID().toString()

  private enum class Size(val label: String, val w: Float, val h: Float) {
    WIDE("wide", 290f, 130f), MID("mid", 170f, 130f), STRIP("strip", 250f, 40f);
    /** The three layouts tell themselves apart by the views they have; the caller also checks the title. */
    fun matches(v: View) = when (this) {
      WIDE -> v.findViewById<View>(R.id.w_s5) != null
      MID -> v.findViewById<View>(R.id.w_label) != null && v.findViewById<View>(R.id.w_s5) == null
      STRIP -> v.findViewById<View>(R.id.w_title) != null && v.findViewById<View>(R.id.w_label) == null
    }
  }

  /** What the system does when a tap on the widget fires its PendingIntent: a launcher is an Activity, an instrumentation Context is not. */
  private class TapContext(base: Context) : ContextWrapper(base) {
    override fun startIntentSender(intent: IntentSender, fillInIntent: Intent?, flagsMask: Int, flagsValues: Int, extraFlags: Int, options: Bundle?) {
      intent.sendIntent(baseContext, 0, fillInIntent, null, null)
    }
  }

  private class SavedSession(val vault: String?, val nodeId: String?, val origin: String?, val keyExisted: Boolean)

  // ---- invented states -------------------------------------------------------------------------------------------------------------------------------------
  private class State(val name: String, val now: Long, val copy: WidgetCopy, val check: (WidgetScreen) -> Boolean, val waiting: Int = 0, val marketUntil: Long = 0, val font: Float = 1f)

  private fun copy(now: Long, reminders: List<WidgetReminder> = emptyList(), notice: WidgetNotice? = null, trips: List<WidgetTrip> = emptyList(), shopping: WidgetShopping? = null, fetchedAt: Long = now) =
    WidgetCopy("node", fetchedAt, reminders, notice, reminders.filter { it.phase == "rang" }.associate { it.id to it.triggeredAt!! }, trips = trips, shopping = shopping)
  private fun scheduled(text: String, due: Long) = WidgetReminder(id(), text, due, "scheduled", false, 1, 1, null, 0, emptyList())

  private val states: List<State> by lazy {
    val bus = WidgetTrip(id(), "ground", "Viagem de ônibus", "Plataforma 7, Rodoviária do Tietê", "Poltrona 12", at(5, 14, 30), zone.id, 120, null)
    val beer = WidgetReminder(id(), "Tira a cerveja do freezer", at(5, 21, 10), "rang", true, 1, 1, at(5, 21, 10), 2, emptyList())
    val list = WidgetShopping(id(), listOf("Café", "Leite", "Sabonete", "Sachê para gato", "Detergente neutro de coco em embalagem econômica de dois litros", "Arroz", "Ovos", "Pão")
      .mapIndexed { i, text -> WidgetItem(text, i >= 6) })
    val market = at(5, 18, 30)
    val noticeAt = at(5, 12, 4)
    listOf(
      State("bus-soon", at(5, 12, 40), copy(at(5, 12, 40), trips = listOf(bus)), { it.label == "Hora de ir" && it.footer != null }),
      State("urgent-reminder", at(5, 21, 15), copy(at(5, 21, 15), reminders = listOf(beer, scheduled("Dentista", at(5, 23, 0))),
        notice = WidgetNotice("c1", "m1", "Aviso qualquer", "Corpo do aviso", at(5, 21, 12))), { it.label == "Agora" && it.answer != null && it.more == 2 }),
      State("unread-notice", at(5, 12, 10), copy(at(5, 12, 10), notice = WidgetNotice("c1", "m1", "A RTX 5080 caiu para R$ 10.799", "Em estoque, à vista no PIX", noticeAt)), { it.label.startsWith("Aviso") }),
      State("shopping-market", market, copy(market, shopping = list), { it.label.startsWith("Compras") && it.shop.size == 8 }, marketUntil = market + 3_600_000L),
      State("next-thing-tomorrow", at(5, 22, 0), copy(at(5, 22, 0), reminders = listOf(scheduled("Levar o carro na revisão", at(6, 9, 0)))), { it.label == "Amanhã" }),
      State("her-line", at(5, 10, 0), copy(at(5, 10, 0)), { it.isLine }),
      State("offline-copy", at(5, 12, 0), copy(at(5, 12, 0), reminders = listOf(scheduled("Dentista", at(5, 15, 30))), fetchedAt = at(4, 6, 10)), { it.stale?.startsWith("sem conexão") == true }, waiting = 1),
      // The largest the system offers on a phone is 1.3; the widget promises nothing cut at that size.
      State("bus-soon-largest-font", at(5, 12, 40), copy(at(5, 12, 40), trips = listOf(bus)), { it.label == "Hora de ir" }, font = LARGEST_FONT),
      State("shopping-market-largest-font", market, copy(market, shopping = list), { it.label.startsWith("Compras") }, marketUntil = market + 3_600_000L, font = LARGEST_FONT),
    )
  }

  // ---- helpers ---------------------------------------------------------------------------------------------------------------------------------------------
  @Suppress("UNCHECKED_CAST")
  private fun <T> main(block: () -> T): T { var result: Any? = null; instrumentation.runOnMainSync { result = block() }; return result as T }
  private fun await(reason: String, timeout: Long = 20_000, condition: () -> Boolean) {
    val end = SystemClock.elapsedRealtime() + timeout
    var ok = condition()
    while (!ok && SystemClock.elapsedRealtime() < end) { SystemClock.sleep(100); ok = condition() }
    assertTrue(reason, ok)
  }
  private fun shell(command: String): String = ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command)).use { it.readBytes().toString(Charsets.UTF_8) }
  private fun title(v: View): String? = v.findViewById<TextView>(R.id.w_title)?.text?.toString()
  private fun activeWork(name: String) = WorkManager.getInstance(context).getWorkInfosForUniqueWork(name).get().filter { !it.state.isFinished }
  /** Pending alarms only: the statistics section remembers alarms long after they were cancelled. */
  private fun widgetAlarm() = shell("dumpsys alarm").substringBefore("Alarm Stats").contains("com.aegis.node.widget.tick")
  private fun density(ctx: Context) = ctx.resources.displayMetrics.density
  private fun px(ctx: Context, dp: Float) = (dp * density(ctx)).roundToInt()

  @Before fun before() {
    assumeTrue("The widget exists from Android 12", Build.VERSION.SDK_INT >= Build.VERSION_CODES.S)
    host.deleteHost()
    assertFalse("A widget is already on this emulator", NodeWidget.hasWidgets(context))
  }

  @After fun after() {
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) return
    runCatching { host.stopListening() }
    host.deleteHost()
    runCatching { shell("appwidget revokebind --package ${context.packageName}") }
    reminderId?.let { runCatching { NodeReminderActions.discardAction(context, it) } }
    saved?.let { restoreSession(it) }
    NodeWidgetStore.erase(context); NodeWidgetShoppingStore.erase(context)
    context.getSharedPreferences("aegis-widget-state", Context.MODE_PRIVATE).edit().clear().commit()
  }

  /** What a launcher does to add one: allocate an identifier and bind the provider (the bind permission is granted to this package for the test). */
  private fun add(): AppWidgetProviderInfo {
    shell("appwidget grantbind --package ${context.packageName}")
    assertTrue("The provider is not registered (values-v31/widget.xml)", manager.getInstalledProvidersForPackage(context.packageName, null).any { it.provider == provider })
    widgetId = host.allocateAppWidgetId()
    assertTrue("The system refused to bind the widget", manager.bindAppWidgetIdIfAllowed(widgetId, provider))
    return manager.getAppWidgetInfo(widgetId)
  }

  private fun frame(view: AppWidgetHostView, ctx: Context): FrameLayout = main { FrameLayout(ctx).apply { setBackgroundColor(Color.BLACK); addView(view) } }

  /**
   * The host view sizes the layout by what is left inside its own padding (8dp, AppWidgetHostView.getDefaultPaddingForWidget), and with no size at all it
   * draws the smallest layout of the size map: the strip. So the view gets the size plus that padding, and the returned lambda lays the frame out again
   * (call it on the main thread; a host view applies a new layout only when it is laid out).
   */
  private fun place(view: AppWidgetHostView, root: FrameLayout, size: Size): () -> Unit {
    val ctx = root.context
    val margin = px(ctx, 8f); val padW = view.paddingLeft + view.paddingRight; val padH = view.paddingTop + view.paddingBottom
    val w = px(ctx, size.w) + padW; val h = px(ctx, size.h) + padH
    main { view.layoutParams = FrameLayout.LayoutParams(w, h); view.updateAppWidgetSize(Bundle(), listOf(SizeF(size.w + padW / density(ctx), size.h + padH / density(ctx)))) }
    return { root.setPadding(margin, margin, margin, margin); root.measure(View.MeasureSpec.makeMeasureSpec(w + 2 * margin, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(h + 2 * margin, View.MeasureSpec.EXACTLY)); root.layout(0, 0, w + 2 * margin, h + 2 * margin) }
  }

  /** The host view swallows a RemoteViews that fails to apply into its error view; applying each layout of the size map straight lets the exception, and the layout that was chosen, reach the report. */
  private fun applyDirect(screen: WidgetScreen, waiting: Int, nodeId: String?, size: Size, label: String) {
    val outcome = main {
      try {
        val one = when (size) { Size.WIDE -> NodeWidgetView.wide(context, screen, waiting, nodeId); Size.MID -> NodeWidgetView.mid(context, screen, waiting, nodeId); Size.STRIP -> NodeWidgetView.strip(context, screen, waiting, nodeId) }
        one.apply(context, FrameLayout(context))
      } catch (e: Throwable) { e }
    }
    if (outcome is Throwable) throw AssertionError("$label ${size.label}: RemoteViews.apply failed: $outcome", outcome)
    val drawn = outcome as View
    assertTrue("$label ${size.label}: RemoteViews.apply chose another layout: ${main { describe(drawn) }}", size.matches(drawn))
    assertEquals("$label ${size.label}", screen.title, main { title(drawn) })
  }

  private fun describe(v: View) = "w_title=${v.findViewById<View>(R.id.w_title) != null} w_label=${v.findViewById<View>(R.id.w_label) != null} w_s5=${v.findViewById<View>(R.id.w_s5) != null} w_foot=${v.findViewById<View>(R.id.w_foot) != null} title='${title(v)}'"

  /** What the host view holds and what the system logged about it, for the report of a layout that did not come. */
  private fun diagnose(view: AppWidgetHostView) = main { "host view ${view.width}x${view.height}px, padding ${view.paddingLeft},${view.paddingTop},${view.paddingRight},${view.paddingBottom}, child ${view.getChildAt(0)?.javaClass?.name}, ${describe(view)}" } +
    "\nlogcat:\n" + shell("logcat -d -t 500 -s AppWidgetHostView RemoteViews AppWidgetHost").lines().takeLast(60).joinToString("\n")

  /** The widget at one of the sizes: the host view gets exactly that size, and the RemoteViews are pushed again until the layout that fits has been drawn. */
  private fun fit(view: AppWidgetHostView, root: FrameLayout, rv: RemoteViews, size: Size, expectedTitle: String) {
    val pass = place(view, root, size)
    main { view.updateAppWidget(rv) }
    var push = SystemClock.elapsedRealtime() + 1_000
    try {
      await("${size.label}: the layout that fits was not drawn with '$expectedTitle'", 15_000) {
        main {
          pass()
          val ok = size.matches(view) && title(view) == expectedTitle
          if (!ok && SystemClock.elapsedRealtime() > push) { view.updateAppWidget(rv); push = SystemClock.elapsedRealtime() + 1_000 }
          ok
        }
      }
    } catch (e: AssertionError) { throw AssertionError("${e.message}\n${diagnose(view)}", e) }
    main { pass() }
    instrumentation.waitForIdleSync()
  }

  /** "Nothing cut": no drawn view reaches outside the one that holds it. */
  private fun cut(view: View): List<String> = buildList {
    fun walk(v: View) {
      if (v.visibility != View.VISIBLE || v !is ViewGroup) return
      for (i in 0 until v.childCount) {
        val c = v.getChildAt(i)
        if (c.visibility == View.VISIBLE && (c.left < 0 || c.top < 0 || c.right > v.width || c.bottom > v.height))
          add("${c.javaClass.simpleName}(${runCatching { c.resources.getResourceEntryName(c.id) }.getOrDefault("-")}) ${c.left},${c.top},${c.right},${c.bottom} in ${v.width}x${v.height}")
        walk(c)
      }
    }
    walk(view)
  }

  private fun save(root: View, name: String) {
    val bitmap = main { Bitmap.createBitmap(root.width, root.height, Bitmap.Config.ARGB_8888).also { root.draw(Canvas(it)) } }
    File(shots, "$name.png").outputStream().use { assertTrue(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) }
  }

  // ---- the tests -------------------------------------------------------------------------------------------------------------------------------------------
  @Test fun everyStateIsDrawnInThreeSizesAndSaved() {
    shots.deleteRecursively(); shots.mkdirs()
    val info = add()
    for (state in states) {
      val screen = NodeWidgetState.compute(state.now, zone, state.copy, emptySet(), true, state.marketUntil)
      assertTrue("${state.name} is not the screen it should be: ${screen.label} / ${screen.title}", state.check(screen))
      // A bigger font is the system's own setting: the context of the host view carries it, as the launcher's would.
      val ctx = if (state.font == 1f) context else context.createConfigurationContext(android.content.res.Configuration(context.resources.configuration).apply { fontScale = state.font })
      val rv = NodeWidgetView.build(context, screen, state.waiting, "node")
      for (size in Size.values()) {
        applyDirect(screen, state.waiting, "node", size, state.name)
        val view = main { host.createView(ctx, widgetId, info) }
        val root = frame(view, ctx)
        fit(view, root, rv, size, screen.title)
        val outside = main { cut(view) }
        assertTrue("${state.name} ${size.label}: cut off: $outside", outside.isEmpty())
        save(root, "${state.name}-${size.label}")
      }
    }
    assertEquals(states.size * Size.values().size, shots.listFiles { f -> f.extension == "png" }!!.size)
  }

  @Test fun addResizeAndRemoveLeaveNothingScheduled() {
    val info = add()
    host.startListening()
    assertTrue(NodeWidget.hasWidgets(context))
    val view = main { host.createView(context, widgetId, info) }
    // Added: the provider draws by itself (nobody is signed in here), sets its alarm and its hourly fetch.
    await("the widget never drew") { main { title(view) == "Abra a Aegis para entrar" } }
    await("no alarm was set for the next change") { widgetAlarm() }
    await("the hourly fetch was not scheduled") { activeWork("aegis-widget-periodic").isNotEmpty() }
    // Resized: the system hands the new size to the provider, and the host picks the layout that fits.
    val root = frame(view, context)
    val signedOut = NodeWidgetState.compute(System.currentTimeMillis(), zone, null, emptySet(), false)
    val rv = NodeWidgetView.build(context, signedOut, 0, null)
    for (size in listOf(Size.MID, Size.STRIP, Size.WIDE)) {
      applyDirect(signedOut, 0, null, size, "signed out")
      fit(view, root, rv, size, "Abra a Aegis para entrar")
      assertEquals(size.w.toDouble(), manager.getAppWidgetOptions(widgetId).getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH).toDouble(), 1.0)
    }
    // Removed: no widget, no alarm, no work left.
    host.deleteAppWidgetId(widgetId)
    await("the widget is still counted") { !NodeWidget.hasWidgets(context) }
    await("an alarm is left") { !widgetAlarm() }
    await("work is left") { activeWork("aegis-widget-periodic").isEmpty() && activeWork("aegis-widget-fetch").isEmpty() }
  }

  @Test fun feitoQueuesTheAnswerAndTheWidgetMovesOn() {
    val nodeId = id(); val reminder = id().also { reminderId = it }
    val now = System.currentTimeMillis()
    saved = seedSession(nodeId)
    NodeWidgetStore.update(context, nodeId) {
      WidgetCopy(nodeId, now, listOf(WidgetReminder(reminder, "Tirar a roupa do varal", now - 60_000, "rang", true, 1, 1, now - 60_000, 0, emptyList())), null, mapOf(reminder to now - 60_000))
    }
    val info = add()
    host.startListening()
    val view = main { host.createView(TapContext(context), widgetId, info) }
    // A launcher always gives its widget a size; without one the host view draws the strip, which has no footer.
    val pass = place(view, frame(view, context), Size.WIDE)
    await("the urgent reminder is not on the widget with Feito") { main { pass(); title(view) == "Tirar a roupa do varal" && view.findViewById<View>(R.id.w_done)?.visibility == View.VISIBLE } }
    // A tap within 700 ms of a change of screen is dropped on purpose.
    SystemClock.sleep(1_200)
    assertTrue("Feito has no tap handler", main { view.findViewById<View>(R.id.w_done).performClick() })
    await("Feito was not queued on the phone") { reminder in NodeReminderActions.pendingReminderIds(context) }
    await("the widget did not move on") { main { pass(); view.findViewById<View>(R.id.w_done)?.visibility != View.VISIBLE && title(view).let { it != null && it != "Tirar a roupa do varal" } } }
    assertTrue("the queue is not shown", main { pass(); view.findViewById<TextView>(R.id.w_foot)?.text?.toString()?.contains("1 para enviar") == true })
  }

  // ---- a signed-in phone, for the tap only -----------------------------------------------------------------------------------------------------------
  private val vaultName = "keyring-aegis-node-identity-v1"
  private val vaultEntry = "installation﻿@﻿com.aegis.node.identity.v1"
  private val origin = "https://127.0.0.1:9"

  /** The vault record the widget reads, sealed with the keystore key the app uses; whatever was there is put back afterwards. */
  private fun seedSession(nodeId: String): SavedSession {
    val vault = context.getSharedPreferences(vaultName, Context.MODE_PRIVATE)
    val binding = NodeNativeNotifications.prefs(context)
    val before = SavedSession(vault.getString(vaultEntry, null), binding.getString("nodeId", null), binding.getString("origin", null), false)
    val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    val existed = store.containsAlias(vaultName)
    if (!existed) KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
      init(KeyGenParameterSpec.Builder(vaultName, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT).setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
    }.generateKey()
    val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.ENCRYPT_MODE, store.getKey(vaultName, null)) }
    val record = JSONObject().put("origin", origin).put("credential", "fixture").put("node", JSONObject().put("id", nodeId).put("enabled", true))
    val sealed = cipher.doFinal(record.toString().toByteArray(Charsets.UTF_8))
    val blob = byteArrayOf(cipher.iv.size.toByte()) + cipher.iv + sealed
    check(vault.edit().putString(vaultEntry, Base64.encodeToString(blob, Base64.NO_WRAP)).commit())
    check(binding.edit().putString("nodeId", nodeId).putString("origin", origin).commit())
    assertEquals(nodeId, NodeNativeSession.read(context)?.nodeId)
    return SavedSession(before.vault, before.nodeId, before.origin, existed)
  }

  private fun restoreSession(before: SavedSession) {
    val vault = context.getSharedPreferences(vaultName, Context.MODE_PRIVATE).edit()
    val binding = NodeNativeNotifications.prefs(context).edit()
    if (before.vault != null) vault.putString(vaultEntry, before.vault) else vault.remove(vaultEntry)
    if (before.nodeId != null) binding.putString("nodeId", before.nodeId) else binding.remove("nodeId")
    if (before.origin != null) binding.putString("origin", before.origin) else binding.remove("origin")
    vault.commit(); binding.commit()
    if (!before.keyExisted) runCatching { KeyStore.getInstance("AndroidKeyStore").apply { load(null) }.deleteEntry(vaultName) }
  }

  private companion object { const val LARGEST_FONT = 1.3f }
}
