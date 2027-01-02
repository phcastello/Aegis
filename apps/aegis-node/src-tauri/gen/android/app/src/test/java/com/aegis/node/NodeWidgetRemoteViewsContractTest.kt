package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/** What a RemoteViews may hold: a view or a call outside these lists makes the launcher show "Problem loading widget" (RemoteViews.java, AppWidgetHostView.getErrorView). */
class NodeWidgetRemoteViewsContractTest {
  private val main = File("src/main")
  // Classes annotated @RemoteView in the framework that the widget may inflate.
  private val allowedViews = setOf("LinearLayout", "FrameLayout", "RelativeLayout", "GridLayout", "TextView", "ImageView", "ProgressBar", "Button", "ImageButton", "Chronometer", "TextClock", "ViewFlipper", "ViewStub")
  // RemoteViews methods and @RemotableViewMethod setters the widget's code calls.
  private val allowedCalls = setOf("setTextViewText", "setViewVisibility", "setOnClickPendingIntent", "setContentDescription", "setTextColor", "setTextViewCompoundDrawablesRelative")

  @Test fun everyWidgetLayoutUsesOnlyViewsARemoteViewsMayInflate() {
    val layouts = File(main, "res/layout").listFiles { f -> f.name.startsWith("widget_") && f.extension == "xml" }!!
    assertEquals(4, layouts.size)
    layouts.forEach { f -> Regex("<([A-Za-z][A-Za-z0-9.]*)").findAll(f.readText()).forEach { assertTrue("${f.name}: <${it.groupValues[1]}> is not a view a widget may inflate", it.groupValues[1] in allowedViews) } }
  }

  @Test fun theWidgetCodeCallsOnlyRemoteMethodsTheHostAccepts() {
    val calls = File(main, "java/com/aegis/node").listFiles { f -> f.name.startsWith("NodeWidget") && f.extension == "kt" }!!
      .flatMap { f -> Regex("\\brv\\.(\\w+)\\(").findAll(f.readText()).map { it.groupValues[1] }.toList() }.toSet()
    assertTrue("no remote call found: the pattern is stale", calls.isNotEmpty())
    assertEquals(emptySet<String>(), calls - allowedCalls)
  }
}
