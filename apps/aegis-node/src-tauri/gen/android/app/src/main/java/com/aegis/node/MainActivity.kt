package com.aegis.node

import android.app.KeyguardManager
import android.app.NotificationManager
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.os.SystemClock
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import android.webkit.WebView
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.ActivityResult
import androidx.activity.result.contract.ActivityResultContract
import androidx.activity.result.contract.ActivityResultContracts
import app.tauri.plugin.Invoke
import app.tauri.plugin.JSObject
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

class MainActivity : TauriActivity() {
  private var currentWebView:WebView?=null
  @Volatile private var readResumed=false
  @Volatile private var lastReminderInputAt=0L
  // Registered with a fixed key at construction: after the activity is recreated, the pending photo
  // result is delivered to this same callback. The file is found through CameraCapture's marker.
  // True while the camera is open: a second tap must not open a second camera over the first.
  @Volatile var photoOpen=false
  @Volatile var photoOpenedAt=0L
  // The pending takePhoto call, resolved when the camera returns. Static: the activity may be recreated meanwhile.
  companion object { @Volatile var photoInvoke:Invoke?=null }
  // The result code is not trusted (see CameraCapture.finish); a content uri returned in the data fills an empty file.
  private object PhotoContract : ActivityResultContract<Uri, ActivityResult>() {
    override fun createIntent(context: Context, input: Uri): Intent = ActivityResultContracts.TakePicture().createIntent(context, input)
    override fun parseResult(resultCode: Int, intent: Intent?) = ActivityResult(resultCode, intent)
  }
  val takePhotoLauncher = activityResultRegistry.register("aegis-take-photo", PhotoContract) { result ->
    photoOpen=false
    var outcome:CameraCapture.Outcome=CameraCapture.Outcome.Failed("X")
    try{
      outcome=CameraCapture.finish(CameraCapture.directory(cacheDir), result.resultCode==Activity.RESULT_OK, SharedChatAttachments.MAX_BYTES){target->
        result.data?.data?.let{returned->contentResolver.openInputStream(returned)?.use{input->target.outputStream().use{input.copyTo(it)}}}
      }
    }catch(_:Exception){}
    when (outcome) {
      is CameraCapture.Outcome.Photo -> SharedChatAttachments.acceptPhoto(outcome.file)
      is CameraCapture.Outcome.Failed -> SharedChatAttachments.rejectPhoto(outcome.code)
      CameraCapture.Outcome.Cancelled -> {}
    }
    // The page awaits this promise, as it does for the gallery, and then takes the files itself.
    photoInvoke?.resolve(JSObject()); photoInvoke=null
    if (outcome !== CameraCapture.Outcome.Cancelled) currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new Event('aegis-shared-attachments'))", null) }
  }
  // A cleared WebView input focus does not mean the Activity is in background.
  // Query the current Activity/window state through the existing closed JNI bridge.
  fun readVisibility(payload:String):String = (readResumed && hasWindowFocus()).toString()
  fun canAnnounceReminder(payload: String): String = (reminderReadiness(payload) != "null").toString()
  fun reminderReadiness(payload: String): String = runCatching {
    val lastInput = lastReminderInputAt
    if (!readResumed || !hasWindowFocus() || lastInput == 0L) return "null"
    val idleMilliseconds = SystemClock.uptimeMillis() - lastInput
    if (idleMilliseconds !in 0L..45_000L) return "null"
    val keyguard = getSystemService(KeyguardManager::class.java)
    val power = getSystemService(PowerManager::class.java)
    val notifications = getSystemService(NotificationManager::class.java)
    val audio = getSystemService(AudioManager::class.java)
    val channelAudible = Build.VERSION.SDK_INT < 26 ||
      notifications.getNotificationChannel(NodeNativeNotifications.CHANNEL)?.let {
        it.importance >= NotificationManager.IMPORTANCE_DEFAULT && it.sound != null
      } == true
    val ready = power.isInteractive && !keyguard.isKeyguardLocked && !keyguard.isDeviceLocked &&
      NodeNativeNotifications.granted(this) && channelAudible &&
      notifications.currentInterruptionFilter == NotificationManager.INTERRUPTION_FILTER_ALL &&
      audio.ringerMode == AudioManager.RINGER_MODE_NORMAL &&
      !audio.isStreamMute(AudioManager.STREAM_MUSIC) && audio.getStreamVolume(AudioManager.STREAM_MUSIC) > 0 &&
      NodeHomeNetwork.canSpeak(this)
    if (!ready || !readResumed || !hasWindowFocus() || lastReminderInputAt < lastInput) return "null"
    // AudioRouting only lets this AudioTrack prefer a device. Android may reroute
    // to a speaker when the device disconnects, so the phone stays daytime-only.
    org.json.JSONObject().put("idleMilliseconds", idleMilliseconds).put("privateAudio", false).toString()
  }.getOrDefault("null")

  private fun noteReminderInput(time: Long) {
    if (readResumed && hasWindowFocus() && time in 1..SystemClock.uptimeMillis())
      lastReminderInputAt = maxOf(lastReminderInputAt, time)
  }
  override fun dispatchTouchEvent(event: MotionEvent): Boolean {
    if (event.actionMasked == MotionEvent.ACTION_DOWN && event.device?.isVirtual == false &&
      (event.isFromSource(InputDevice.SOURCE_TOUCHSCREEN) || event.isFromSource(InputDevice.SOURCE_MOUSE)))
      noteReminderInput(event.eventTime)
    return super.dispatchTouchEvent(event)
  }
  override fun dispatchKeyEvent(event: KeyEvent): Boolean {
    if (event.action == KeyEvent.ACTION_DOWN && event.repeatCount == 0 &&
      (event.flags and (KeyEvent.FLAG_VIRTUAL_HARD_KEY or KeyEvent.FLAG_SOFT_KEYBOARD)) == 0 &&
      event.device?.isVirtual == false && event.isFromSource(InputDevice.SOURCE_KEYBOARD))
      noteReminderInput(event.eventTime)
    // In a call-like audio mode Android sends the volume keys to the call stream, even with volumeControlStream set to media.
    if ((event.keyCode == KeyEvent.KEYCODE_VOLUME_UP || event.keyCode == KeyEvent.KEYCODE_VOLUME_DOWN) && NodeHandsFree.runtime(this).volumeKeysActive()) {
      HandsFreeVolumeKeys.direction(event)?.let { HandsFreeVolumeKeys.adjustMedia(getSystemService(android.media.AudioManager::class.java), it) }
      return true
    }
    return super.dispatchKeyEvent(event)
  }
  private fun notifyReadVisibility() {
    currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new Event('aegis-app-visibility'))",null) }
  }
  override fun onWindowFocusChanged(hasFocus:Boolean) {
    super.onWindowFocusChanged(hasFocus)
    if (!hasFocus) lastReminderInputAt = 0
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
  // The WebView says which conversation is open and what the server lists as running; Rust forwards it.
  fun answerView(payload:String):String {
    val json=org.json.JSONObject(payload)
    val active=json.optJSONArray("active")?.let { list -> (0 until list.length()).map { list.getString(it) }.toSet() }
    NodeAnswerStatus.view(this,if(json.isNull("conversationId")) null else json.optString("conversationId"),active)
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
    // The widget's microphone when hands-free cannot answer: the open app starts recording, as its own button does.
    if (intent.getBooleanExtra("widgetVoice", false)) {
      intent.removeExtra("widgetVoice")
      currentWebView?.post { currentWebView?.evaluateJavascript("window.dispatchEvent(new CustomEvent('aegis-widget-voice'))", null) }
    }
    val conversation = NodeConversationNotificationDestination.parse(intent.getStringExtra("conversationId"), intent.getStringExtra("messageId"))
    intent.removeExtra("conversationId")
    intent.removeExtra("messageId")
    if (conversation != null) {
      NodeWidget.noticeOpened(this, conversation.conversationId, conversation.messageId)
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
    volumeControlStream=android.media.AudioManager.STREAM_MUSIC
    NodeNativeNotifications.initialize(this)
    onBackPressedDispatcher.addCallback(this,settingsBack)
    NodeUpdates.cleanup(this)
    NodeUpdates.background{try{NodeUpdateInstall.onStart(this)}catch(_:Exception){}}
    CameraCapture.sweepOncePerProcess(CameraCapture.directory(cacheDir))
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
    readResumed=true;NodeSpokenReminder.appResumed=true
    NodeUpdates.background{try{NodeUpdateInstall.onResume(this)}catch(_:Exception){}}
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
    readResumed=false;NodeSpokenReminder.appResumed=false
    lastReminderInputAt=0
    if(NodeConversationChanges.listener===conversationChanged)NodeConversationChanges.listener=null
    voiceSearchGeneration++
    if(NodeConversationChanges.voiceSearchListener===voiceSearchProgress)NodeConversationChanges.voiceSearchListener=null
    notifyReadVisibility()
    NodeBackgroundWork.actionsChanged=null
    connectivityCallback?.let{try{getSystemService(android.net.ConnectivityManager::class.java).unregisterNetworkCallback(it)}catch(_:Exception){}}
    connectivityCallback=null
    NodeAnswerStatus.view(this,null,null)
    NodeWidget.refresh(this); NodeWidget.requestFetch(this)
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
  fun handsFreeMusicTestState(payload:String):String=NodeHandsFreeMusicTest.state()
  fun handsFreeMusicTestStart(payload:String):String=NodeHandsFreeMusicTest.start(this)
  fun handsFreeMusicTestAnswer(payload:String):String=NodeHandsFreeMusicTest.answer(payload)
  fun handsFreeMusicTestStop(payload:String):String=NodeHandsFreeMusicTest.stop()
  fun handsFreeMusicTestRecord(payload:String):String=NodeHandsFreeMusicTest.record(this)
  fun handsFreeMusicTestRecordEnd(payload:String):String=NodeHandsFreeMusicTest.recordEnd(this)
  fun handsFreeMusicTestSend(payload:String):String=NodeHandsFreeMusicTest.send(this)
  fun handsFreeCallRecordState(payload:String):String=NodeCallRecord.state(this)
  fun handsFreeCallRecordStart(payload:String):String=NodeCallRecord.start(this,payload)
  fun handsFreeCallRecordPause(payload:String):String=NodeCallRecord.pause(this)
  fun handsFreeCallRecordEnd(payload:String):String=NodeCallRecord.end(this)
  fun handsFreeCallRecordList(payload:String):String=NodeCallRecord.list(this)
  fun handsFreeCallRecordClip(payload:String):String=NodeCallRecord.clip(this,payload)
  fun handsFreeCallRecordDiscard(payload:String):String=NodeCallRecord.discard(this,payload)
  fun handsFreeCallRecordSend(payload:String):String=NodeCallRecord.send(this)
  fun handsFreeEchoTestState(payload:String):String=NodeEchoTest.state(this)
  fun handsFreeEchoTestStart(payload:String):String=NodeEchoTest.start(this,payload)
  fun handsFreeEchoTestPause(payload:String):String=NodeEchoTest.pause(this)
  fun handsFreeEchoTestEnd(payload:String):String=NodeEchoTest.end(this)
  fun handsFreeEchoTestList(payload:String):String=NodeEchoTest.list(this)
  fun handsFreeEchoTestClip(payload:String):String=NodeEchoTest.clip(this,payload)
  fun handsFreeEchoTestDiscard(payload:String):String=NodeEchoTest.discard(this,payload)
  fun handsFreeEchoTestSend(payload:String):String=NodeEchoTest.send(this)
  // Leaving the app or turning the screen off ends the test: the microphone is not ours in the background.
  override fun onStop(){NodeHandsFreeMusicTest.stop("left",false);super.onStop()}
  fun handsFreeCollectionConfigure(payload:String):String=NodeHandsFree.configureCollection(this,payload)
  fun handsFreeCollectionDelete(payload:String):String=NodeHandsFree.deleteCollection(this)
  override fun onDestroy(){NodeHandsFreeMusicTest.stop("left",false);NodeExternalPlaybackReference.cancelPendingConsent();NodeManualSpeech.cancel();super.onDestroy();NodeHandsFree.runtime(this).releaseActivityAudio()}

}
