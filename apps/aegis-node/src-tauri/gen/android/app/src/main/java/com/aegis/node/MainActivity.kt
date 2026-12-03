package com.aegis.node

import android.os.Bundle
import android.webkit.WebView
import androidx.activity.enableEdgeToEdge
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

class MainActivity : TauriActivity() {
  private var currentWebView:WebView?=null
  @Volatile private var readResumed=false
  @Volatile private var readFocused=false
  // A cleared WebView input focus does not mean the Activity is in background.
  // Query the current Activity/window state through the existing closed JNI bridge.
  fun readVisibility(payload:String):String = (readResumed && hasWindowFocus()).toString()
  fun canAnnounceReminder(payload: String): String = (reminderReadiness(payload) != "null").toString()
  fun reminderReadiness(payload: String): String =
    if (NodeReminderSpeech.ready(this)) NodeReminderSpeech.activity().toString() else "null"

  fun spokenReminderPreference(payload: String): String =
    NodeReminderSpeech.preference(this, org.json.JSONObject(payload)).toString()

  @Volatile private var lastInput: Long? = null
  override fun onUserInteraction() {
    super.onUserInteraction()
    lastInput = android.os.SystemClock.elapsedRealtime()
  }

  companion object {
    internal fun recentInputAge(): Long? = instance.get()?.takeIf { it.readResumed && it.readFocused }?.lastInput?.let {
      (android.os.SystemClock.elapsedRealtime() - it).takeIf { age -> age in 0L..45_000L }
    }
    @Volatile private var instance = java.lang.ref.WeakReference<MainActivity>(null)
    internal fun reminderWindowFocused() = instance.get()?.let { it.readResumed && it.readFocused } == true
    internal fun reminderSpoken(scope: String, claim: org.json.JSONObject, startedFocused: Boolean) {
      val activity = instance.get() ?: return
      activity.runOnUiThread {
        val view = activity.currentWebView ?: return@runOnUiThread
        if (instance.get() !== activity || NodeNativeSession.read(activity)?.nodeId != scope) return@runOnUiThread
        claim.put("spokenAt", System.currentTimeMillis()).put("focusedAtCompletion", startedFocused && reminderWindowFocused())
        val payload = org.json.JSONObject.quote(claim.toString())
        view.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-android-reminder-spoken',{detail:JSON.parse($payload)}))", null)
      }
    }
  }
  private fun notifyReadVisibility() {
    currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new Event('aegis-app-visibility'))",null) }
  }
  override fun onWindowFocusChanged(hasFocus:Boolean) {
    super.onWindowFocusChanged(hasFocus)
    readFocused=hasFocus
    notifyReadVisibility()
  }
  private val settingsBack=object:androidx.activity.OnBackPressedCallback(false) {
    override fun handleOnBackPressed() { currentWebView?.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-back'))",null) }
  }
  fun settingsOpen(payload:String):String {
    val enabled=org.json.JSONObject(payload).getBoolean("open")
    runOnUiThread { settingsBack.isEnabled=enabled }
    return "success"
  }
  fun hideKeyboard(payload:String):String {
    runOnUiThread {
      val view=currentFocus ?: currentWebView
      view?.let {
        (getSystemService(android.content.Context.INPUT_METHOD_SERVICE) as android.view.inputmethod.InputMethodManager).hideSoftInputFromWindow(it.windowToken,0)
        it.clearFocus()
      }
      ViewCompat.getWindowInsetsController(window.decorView)?.hide(WindowInsetsCompat.Type.ime())
    }
    return "success"
  }
  override fun onNewIntent(intent:android.content.Intent) {
    super.onNewIntent(intent)
    receiveShare(intent)
    openReminder(intent)
  }
  private fun receiveShare(intent: android.content.Intent?) {
    if (SharedChatAttachments.accept(intent))
      currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new Event('aegis-shared-attachments'))", null) }
  }
  private fun openReminder(intent:android.content.Intent?) {
    if (intent == null) return
    val conversation = NodeConversationNotificationDestination.parse(intent.getStringExtra("conversationId"), intent.getStringExtra("messageId"))
    intent.removeExtra("conversationId")
    intent.removeExtra("messageId")
    if (conversation != null) {
      val prefs = NodeNativeNotifications.prefs(this).edit().putString("pendingConversationOpen", conversation.conversationId)
      if (conversation.messageId == null) prefs.remove("pendingConversationMessageOpen")
      else prefs.putString("pendingConversationMessageOpen", conversation.messageId)
      prefs.commit()
      val detail = org.json.JSONObject().put("conversationId", conversation.conversationId)
        .put("messageId", conversation.messageId ?: org.json.JSONObject.NULL)
      currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-conversation-open',{detail:$detail}))", null) }
    }
    val id=intent.getStringExtra("reminderId") ?: return
    intent.removeExtra("reminderId")
    try { if(java.util.UUID.fromString(id).toString()!=id)return }catch(_:Exception){return}
    NodeNativeNotifications.prefs(this).edit().putString("pendingReminderOpen",id).commit()
    currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-reminder-open',{detail:{reminderId:'$id'}}))",null) }
  }
  override fun onCreate(savedInstanceState: Bundle?) {
    enableEdgeToEdge()
    super.onCreate(savedInstanceState)
    instance = java.lang.ref.WeakReference(this)
    volumeControlStream=android.media.AudioManager.STREAM_MUSIC
    NodeNativeNotifications.initialize(this)
    onBackPressedDispatcher.addCallback(this,settingsBack)
    NodeUpdates.cleanup(this)
    receiveShare(intent)
    openReminder(intent)
  }

  private var connectivityCallback:android.net.ConnectivityManager.NetworkCallback?=null
  private val conversationChanged: (org.json.JSONObject) -> Unit = { event ->
    val payload=event.toString()
    currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-conversation-changed',{detail:$payload}))",null) }
  }
  @Volatile private var voiceSearchGeneration=0L
  private val voiceSearchProgress: (String, org.json.JSONObject) -> Unit = progress@ { fingerprint,event ->
    val payload=org.json.JSONObject.quote(event.toString())
    val view=currentWebView ?: return@progress
    val generation=voiceSearchGeneration
    view.post {
      // An observer queued before a pause or identity replacement must not appear in the next session.
      if(readResumed && currentWebView===view && voiceSearchGeneration==generation &&
        try { NodeNativeSession.read(this)?.let{NodeNativeSession.fingerprint(it)}==fingerprint }catch(_:Exception){false})
        view.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-android-voice-chat-stream',{detail:JSON.parse($payload)}))",null)
    }
  }
  // Native Rust JNI only; replay is read-only so a failed WebView fetch never consumes an event.
  fun conversationChanges(payload:String):String = synchronized(NodeConversationChanges) {
    NodeConversationChanges.snapshot(NodeNativeSession.read(this))
  }
  override fun onResume() {
    super.onResume()
    readResumed=true
    NodeConversationChanges.listener=conversationChanged
    voiceSearchGeneration++
    NodeConversationChanges.voiceSearchListener=voiceSearchProgress
    notifyReadVisibility()
    NodeBackgroundWork.actionsChanged={currentWebView?.post{currentWebView?.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-reminder-actions-changed'))",null)}}
    if(connectivityCallback==null) {
      val callback=object:android.net.ConnectivityManager.NetworkCallback() {
        override fun onCapabilitiesChanged(network:android.net.Network,capabilities:android.net.NetworkCapabilities) {
          if(capabilities.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET))NodeBackgroundWork.foregroundActions(this@MainActivity)
        }
      }
      try{getSystemService(android.net.ConnectivityManager::class.java).registerDefaultNetworkCallback(callback);connectivityCallback=callback}catch(_:Exception){}
    }
    NodeBackgroundWork.foregroundActions(this)
    NodeHandsFree.runtime(this).recoverFromSystem()
  }
  override fun onPause() {
    readResumed=false
    if(NodeConversationChanges.listener===conversationChanged)NodeConversationChanges.listener=null
    voiceSearchGeneration++
    if(NodeConversationChanges.voiceSearchListener===voiceSearchProgress)NodeConversationChanges.voiceSearchListener=null
    notifyReadVisibility()
    NodeBackgroundWork.actionsChanged=null
    connectivityCallback?.let{try{getSystemService(android.net.ConnectivityManager::class.java).unregisterNetworkCallback(it)}catch(_:Exception){}}
    connectivityCallback=null
    super.onPause()
  }

  // Native Rust JNI only; deliberately not a JavascriptInterface or arbitrary command API.
  fun consumeReminderOpen(payload:String):String {
    val prefs=NodeNativeNotifications.prefs(this)
    val id=prefs.getString("pendingReminderOpen",null)
    val conversation = NodeConversationNotificationDestination.parse(
      prefs.getString("pendingConversationOpen", null), prefs.getString("pendingConversationMessageOpen", null))
    prefs.edit().remove("pendingReminderOpen").remove("pendingConversationOpen").remove("pendingConversationMessageOpen").commit()
    return org.json.JSONObject().put("reminderId", id ?: org.json.JSONObject.NULL)
      .put("conversationId", conversation?.conversationId ?: org.json.JSONObject.NULL)
      .put("messageId", conversation?.messageId ?: org.json.JSONObject.NULL).toString()
  }
  fun nodeActionState(payload:String):String {
    return NodeReminderActions.diagnostics(this).toString()
  }
  fun showNodeNotification(payload: String): String = NodeNativeNotifications.fromCommand(this, payload).json()
  fun showNodeNotificationLive(payload:String):String=NodeNativeNotifications.fromLiveCommand(this,payload).json()

  // Sensitive state is returned only to native Rust; these are not WebView interfaces.
  fun nodePushState(payload:String):String {
    NodeNativeNotifications.initialize(this)
    return org.json.JSONObject()
      .put("configured",com.google.firebase.FirebaseApp.getApps(this).isNotEmpty())
      .put("granted",NodeNativeNotifications.granted(this))
      .put("token",NodeNativeNotifications.prefs(this).getString("token",null)).toString()
  }

  fun bindNodePush(payload:String):String {return try {
    val value=org.json.JSONObject(payload)
    val id=if(value.isNull("nodeId")) null else value.getString("nodeId")
    if(id!=null && java.util.UUID.fromString(id).toString()!=id) "failed"
    else {
      val prefs=NodeNativeNotifications.prefs(this)
      val origin=value.optString("origin")
      require(NodeNativeSession.validOrigin(origin,this))
      if(!NodeNativeSession.bindingAllowed(this,id,origin))return "failed"
      if(id!=null) { NodeGeofenceRuntime.bindIdentity(this,id) }
      synchronized(NodeNotificationGate.lock) {
        if(!applyForCurrentIdentity({NodeNativeSession.bindingAllowed(this,id,origin)}) {
          if(prefs.getString("nodeId",null)!=id || prefs.getString("origin",null)!=origin) check(prefs.edit().putString("nodeId",id).putString("origin",origin).commit())
        })return "failed"
      }
      if(id!=null) { NodeBackgroundWork.enqueue(this); NodeBackgroundWork.scheduleRenewal(this); NodeBackgroundWork.foregroundActions(this) } else NodeGeofences.background{NodeGeofences.clearIfUnbound(this,origin)}
      "success"
    }
  } catch(_:Exception){"failed"} }

  override fun onWebViewCreate(webView: WebView) {
    super.onWebViewCreate(webView)
    currentWebView=webView
    webView.postDelayed({openReminder(intent)},1000)
    // Respect Android edge-to-edge system bars/cutouts and the soft keyboard.
    // Resize the native content viewport; shared Vue's visualViewport handling remains intact.
    val content = findViewById<android.view.View>(android.R.id.content)
    ViewCompat.setOnApplyWindowInsetsListener(content) { view, insets ->
      val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout())
      val keyboard = insets.getInsets(WindowInsetsCompat.Type.ime())
      view.setPadding(bars.left, bars.top, bars.right, maxOf(bars.bottom, keyboard.bottom))
      insets
    }
    ViewCompat.requestApplyInsets(content)
  }
  fun handsFreeState(payload:String):String=NodeHandsFree.state(this)
  fun handsFreeConfigure(payload:String):String=NodeHandsFree.configure(this,payload)
  fun handsFreeBatteryStart(payload:String):String=NodeHandsFree.batteryStart(this,payload)
  fun handsFreeBatteryFinish(payload:String):String=NodeHandsFree.batteryFinish(this)
  fun handsFreeBatteryAutoStart(payload:String):String=NodeHandsFree.batteryAutoStart(this,payload)
  fun handsFreeBatteryAutoCancel(payload:String):String=NodeHandsFree.batteryAutoCancel(this)
  fun handsFreeManualAcquire(payload:String):String=NodeHandsFree.manualAcquire(this,payload)
  fun handsFreeManualRelease(payload:String):String=NodeHandsFree.manualRelease(this,payload)
  fun handsFreeCancel(payload:String):String=NodeHandsFree.cancel(this)
  fun handsFreeCollectionConfigure(payload:String):String=NodeHandsFree.configureCollection(this,payload)
  fun handsFreeCollectionDelete(payload:String):String=NodeHandsFree.deleteCollection(this)
  override fun onDestroy(){if(instance.get()===this)instance.clear();NodeExternalPlaybackReference.cancelPendingConsent();NodeManualSpeech.cancel();super.onDestroy();NodeHandsFree.runtime(this).releaseActivityAudio()}

}
