package com.aegis.node

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.media.AudioRecordingConfiguration
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.service.voice.VoiceInteractionService
import android.service.voice.VoiceInteractionSession
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat

/** System-selected assistant, never started as an arbitrary background microphone service. */
class NodeVoiceInteractionService:VoiceInteractionService() {
    private val lifecycle = HandsFreeAssistantLifecycle()
    private val ready: Boolean get() = lifecycle.ready && current === this
    @Volatile private var foreground=false
    private val presentation=HandsFreePresentationPolicy()
    private val main=Handler(Looper.getMainLooper())
    private val runtime by lazy{NodeHandsFree.runtime(this)}
    private var callbacks: ReadyCallbacks? = null

    // Each onReady owns its own registrations. A callback queued by Android before
    // onShutdown must never interrupt a new capture after a subsequent onReady.
    private inner class ReadyCallbacks(private val cycle: HandsFreeAssistantLifecycle.Cycle) {
        private val active: Boolean get() = ready && lifecycle.isCurrent(cycle)
        private var receiverRegistered = false
        private var devicesRegistered = false
        private var recordingRegistered = false
        private var modeListener: Any? = null
        private var thermalListener: Any? = null
        private var externalRecording: Boolean? = null
        private val recovery = Runnable { if (active) runtime.reconcile() }

        private val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                if (intent.action == Intent.ACTION_USER_PRESENT) NodeWidget.onUnlock(context)
                if (!active) return
                if (intent.action == ACTION_STOP) {
                    runtime.configure(false, false)
                    return
                }
                if (intent.action == Intent.ACTION_SCREEN_OFF) {
                    // Honor all screen-off transitions for the rest of an activation.
                    presentation.screenOff()
                    NodeVoiceInteractionSession.current?.suppressScreenOn()
                }
                if (intent.action == Intent.ACTION_POWER_CONNECTED) runtime.interruptBatteryStudy("charging")
                if (intent.action == android.os.PowerManager.ACTION_POWER_SAVE_MODE_CHANGED) runtime.interruptBatteryStudy("power_mode_changed")
                snapshot(intent)
                if (intent.action == "android.media.action.MICROPHONE_MUTE_CHANGED") {
                    runtime.closeResponseCapture()
                    runtime.interruptBatteryStudy("microphone_changed")
                    runtime.recoverFromSystem()
                } else if (intent.action != Intent.ACTION_BATTERY_CHANGED) runtime.reconcile()
            }
        }
        private val recording = object : AudioManager.AudioRecordingCallback() {
            override fun onRecordingConfigChanged(configs: MutableList<AudioRecordingConfiguration>) {
                if (!active) return
                // Keep only availability. Filter recently owned AudioRecord IDs so our own
                // release cannot replenish the failure budget and cause a retry loop.
                val external = configs.any { !runtime.isOwnAudioSession(it.clientAudioSessionId) }
                val externalEnded = externalRecording == true && !external
                externalRecording = external
                if (external) {
                    runtime.closeResponseCapture()
                    runtime.interruptBatteryStudy("external_recording")
                }
                main.removeCallbacks(recovery)
                if (externalEnded) runtime.recoverFromSystem() else main.postDelayed(recovery, 2000)
            }
        }
        private val devices = object : AudioDeviceCallback() {
            override fun onAudioDevicesAdded(addedDevices: Array<out AudioDeviceInfo>) = changed()
            override fun onAudioDevicesRemoved(removedDevices: Array<out AudioDeviceInfo>) = changed()
            private fun changed() {
                if (!active) return
                runtime.metrics.event("audio_route_changed")
                runtime.closeResponseCapture()
                runtime.interruptBatteryStudy("audio_route_changed")
                runtime.recoverFromSystem()
            }
        }

        fun register() {
            ContextCompat.registerReceiver(this@NodeVoiceInteractionService, receiver, IntentFilter().apply {
                addAction(ACTION_STOP); addAction(Intent.ACTION_SCREEN_ON); addAction(Intent.ACTION_SCREEN_OFF); addAction(Intent.ACTION_USER_PRESENT)
                addAction(Intent.ACTION_BATTERY_CHANGED); addAction("android.media.action.MICROPHONE_MUTE_CHANGED")
                addAction(Intent.ACTION_POWER_CONNECTED); addAction(Intent.ACTION_POWER_DISCONNECTED)
                addAction(android.os.PowerManager.ACTION_POWER_SAVE_MODE_CHANGED)
                addAction(android.os.PowerManager.ACTION_DEVICE_IDLE_MODE_CHANGED)
            }, ContextCompat.RECEIVER_NOT_EXPORTED)
            receiverRegistered = true
            val manager = getSystemService(AudioManager::class.java)
            manager.registerAudioDeviceCallback(devices, main)
            devicesRegistered = true
            manager.registerAudioRecordingCallback(recording, main)
            recordingRegistered = true
            if (Build.VERSION.SDK_INT >= 31) {
                val listener = AudioManager.OnModeChangedListener {
                    if (active) {
                        runtime.metrics.event("audio_mode_changed")
                        runtime.closeResponseCapture()
                        runtime.interruptBatteryStudy("audio_mode_changed")
                        runtime.recoverFromSystem()
                    }
                }
                manager.addOnModeChangedListener(mainExecutor, listener)
                modeListener = listener
            }
            if (Build.VERSION.SDK_INT >= 29) {
                val listener = android.os.PowerManager.OnThermalStatusChangedListener {
                    if (active) runtime.observeBattery(force = true)
                }
                getSystemService(android.os.PowerManager::class.java).addThermalStatusListener(mainExecutor, listener)
                thermalListener = listener
            }
        }

        fun unregister() {
            main.removeCallbacks(recovery)
            val manager = getSystemService(AudioManager::class.java)
            if (receiverRegistered) unregisterSafely { unregisterReceiver(receiver) }
            if (devicesRegistered) unregisterSafely { manager.unregisterAudioDeviceCallback(devices) }
            if (recordingRegistered) unregisterSafely { manager.unregisterAudioRecordingCallback(recording) }
            if (Build.VERSION.SDK_INT >= 31) modeListener?.let { listener ->
                unregisterSafely { manager.removeOnModeChangedListener(listener as AudioManager.OnModeChangedListener) }
            }
            if (Build.VERSION.SDK_INT >= 29) thermalListener?.let { listener ->
                unregisterSafely {
                    getSystemService(android.os.PowerManager::class.java).removeThermalStatusListener(listener as android.os.PowerManager.OnThermalStatusChangedListener)
                }
            }
        }

        private fun unregisterSafely(action: () -> Unit) {
            try { action() }
            catch (_: RuntimeException) { runtime.metrics.event("assistant_callback_cleanup_failed") }
        }
    }

    override fun onReady() {
        super.onReady()
        // A process recreated only for the assistant must also give the services back after an update.
        NodeUpdates.background { try { NodeUpdateInstall.onStart(this) } catch (_: Exception) {} }
        if (!NodeHandsFree.selected(this)) return
        val cycle = lifecycle.onReady() ?: return
        current = this
        val registrations = ReadyCallbacks(cycle)
        callbacks = registrations
        try {
            // The assistant has no need for content or screenshots from the foreground application.
            setDisabledShowContext(VoiceInteractionSession.SHOW_WITH_ASSIST or VoiceInteractionSession.SHOW_WITH_SCREENSHOT)
            registrations.register()
            snapshot(null)
            runtime.attach(this)
        } catch (_: RuntimeException) {
            // Allow a subsequent system-ready callback to retry after partial registration.
            lifecycle.onShutdown()
            tearDown()
            runtime.metrics.event("assistant_attach_failed")
            runtime.recoverFromSystem()
        }
    }
    private fun snapshot(intent:Intent?) {
        val power=getSystemService(android.os.PowerManager::class.java)
        val keyguard=getSystemService(android.app.KeyguardManager::class.java)
        runtime.screenLocked=keyguard.isKeyguardLocked;runtime.screenInteractive=power.isInteractive
        val battery=if(intent?.action==Intent.ACTION_BATTERY_CHANGED)intent else registerReceiver(null,IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level=battery?.getIntExtra("level",-1)?:-1;val scale=battery?.getIntExtra("scale",-1)?:-1
        val percent=if(level>=0 && scale>0)level*100/scale else null
        val status=battery?.getIntExtra("status",-1)
        runtime.metrics.device(runtime.screenLocked,runtime.screenInteractive,percent,status?.let{it==android.os.BatteryManager.BATTERY_STATUS_CHARGING || it==android.os.BatteryManager.BATTERY_STATUS_FULL})
        runtime.observeBattery(force=intent?.action!=Intent.ACTION_BATTERY_CHANGED)
    }
    internal fun ensureForeground():Boolean {
        if(!ready)return false
        return try {
            val manager=getSystemService(NotificationManager::class.java)
            if(Build.VERSION.SDK_INT>=26)manager.createNotificationChannel(NotificationChannel(CHANNEL,"Hands-free Aegis",NotificationManager.IMPORTANCE_LOW).apply{setShowBadge(false)})
            val notification=notification("Preparando escuta local.")
            if(Build.VERSION.SDK_INT>=29)startForeground(NOTIFICATION,notification,ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE) else startForeground(NOTIFICATION,notification)
            foreground=true;true
        }catch(_:Exception){runtime.metrics.event("foreground_start_denied");false}
    }
    private fun notification(text:String):android.app.Notification {
        val open=PendingIntent.getActivity(this,580,Intent(this,MainActivity::class.java),PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        val stop=PendingIntent.getBroadcast(this,581,Intent(ACTION_STOP).setPackage(packageName),PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        return NotificationCompat.Builder(this,CHANNEL).setContentTitle("Aegis hands-free").setContentText(text).setSmallIcon(android.R.drawable.ic_btn_speak_now)
            .setContentIntent(open).setOngoing(true).setSilent(true).setPriority(NotificationCompat.PRIORITY_LOW).addAction(0,"Desligar",stop).build()
    }
    internal fun updateNotification(text:String){if(foreground)getSystemService(NotificationManager::class.java).notify(NOTIFICATION,notification(text))}
    internal fun stopHandsFreeForeground(){if(foreground){foreground=false;stopForeground(STOP_FOREGROUND_REMOVE)}}
    internal fun acceptedHandsFreeActivation(token:String){if(ready)presentation.accepted(token)}
    internal fun presentationDecision(token:String,wakeScreen:Boolean):HandsFreePresentationPolicy.Decision =
        if(ready)presentation.begin(token,wakeScreen) else HandsFreePresentationPolicy.Decision(false,false)
    internal fun screenTurnedOff(token:String)=presentation.turnedOff(token)
    internal fun showHandsFreeSession(token:String,wakeScreen:Boolean=false):Boolean {
        if(!ready)return false
        presentation.accepted(token)
        showSession(Bundle().apply{putBoolean("activation",true);putString("sessionId",token);putBoolean("wakeScreen",wakeScreen)},0)
        return true
    }
    override fun onLaunchVoiceAssistFromKeyguard(){if(ready)showSession(Bundle(),0)}
    /** The widget's microphone: the same panel the lock-screen assistant gesture opens, listening without the wake word. False while the service is not ready. */
    internal fun launchFromWidget():Boolean { if(!ready)return false; showSession(Bundle(),0); return true }
    override fun onShutdown(){if(lifecycle.onShutdown())tearDown();super.onShutdown()}
    override fun onDestroy(){if(lifecycle.onDestroy())tearDown();super.onDestroy()}
    private fun tearDown() {
        if (current === this) current = null
        val registrations = callbacks
        callbacks = null
        try {
            registrations?.unregister()
        } finally {
            runtime.detach(this)
            stopHandsFreeForeground()
        }
    }
    companion object {@Volatile internal var current:NodeVoiceInteractionService?=null;private const val CHANNEL="aegis-hands-free";private const val NOTIFICATION=580;private const val ACTION_STOP="com.aegis.node.HANDS_FREE_STOP"}
}
