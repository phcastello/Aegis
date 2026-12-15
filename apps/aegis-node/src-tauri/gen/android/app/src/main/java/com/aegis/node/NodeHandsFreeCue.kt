package com.aegis.node

import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioTimestamp
import android.media.AudioTrack
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

/** Clock shared with the capture read. A failed cue also releases the readiness gate. */
internal class HandsFreeCueCompletion {
    @Volatile private var completedAtMs:Long?=null
    fun completedBy(readReturnedAtMs:Long):Boolean=completedAtMs?.let{it<=readReturnedAtMs}?:false
    fun complete(){completedAtMs=System.nanoTime()/1_000_000L}
}

internal enum class HandsFreeCueFailure { SETUP, PLAYBACK, MARKER_TIMEOUT }

/** Tiny local PCM cue. Its worker never blocks capture, the UI or a detector handoff. */
internal class HandsFreeActivationCue(private val failure:(HandsFreeCueFailure)->Unit={}) {
    private val generation=AtomicInteger()
    private val lock=Any()
    private val executor=ThreadPoolExecutor(1,1,30,TimeUnit.SECONDS,ArrayBlockingQueue<Runnable>(1),
        {r->Thread(r,"AegisActivationCue").apply{isDaemon=true}},ThreadPoolExecutor.DiscardOldestPolicy())
        .apply{allowCoreThreadTimeOut(true)}
    @Volatile private var active:AudioTrack?=null
    @Volatile private var completion:CountDownLatch?=null
    fun play(wakeLatency:HandsFreeWakeLatency?=null,onFirstHead:(Long)->Unit={},onStarted:(Long)->Unit={}):HandsFreeCueCompletion {
        val token=generation.incrementAndGet()
        val ready=HandsFreeCueCompletion()
        val requestedAt=System.nanoTime()
        wakeLatency?.mark("cue_enqueued")
        executor.execute {
            val workerAtMs=if(wakeLatency!=null)SystemClock.elapsedRealtime() else 0L
            var player:AudioTrack?=null
            var startedDelay:Long?=null
            var firstHeadDelay:Long?=null
            var playAtMs:Long?=null
            var playedNanos=0L
            var presentedDelayNs:Long?=null
            var routeToken:String?=null
            var headAtMs:Long?=null
            var phase=HandsFreeCueFailure.SETUP
            var failureReason:HandsFreeCueFailure?=null
            // Platform estimate of when frame 0 was presented, relative to play(); not a measurement of sound.
            // The last successful platform timestamp wins; a null result keeps the earlier estimate.
            fun presentedDelay(track:AudioTrack):Long? {
                if(wakeLatency==null)return null
                val timestamp=AudioTimestamp()
                val ok=try{track.getTimestamp(timestamp)}catch(_:RuntimeException){return null}
                if(!ok)return null
                return timestamp.nanoTime-timestamp.framePosition*1_000_000_000L/HandsFreeCueSignal.SAMPLE_RATE-playedNanos
            }
            // Preview diagnostics only; the route query is valid only while the track plays, and a failing query leaves no key.
            fun readRoute(track:AudioTrack) {
                if(wakeLatency?.diagnostics==true)routeToken=try{HandsFreeCueRoute.token(track.routedDevice?.type)}catch(_:RuntimeException){null}
            }
            fun observePlaybackHead(track:AudioTrack):Int {
                val head=track.playbackHeadPosition
                if(head>0 && firstHeadDelay==null) {
                    firstHeadDelay=(System.nanoTime()-requestedAt)/1_000_000L
                    if(wakeLatency!=null)headAtMs=SystemClock.elapsedRealtime()
                    readRoute(track)
                }
                return head
            }
            try {
                if(token!=generation.get())return@execute
                val pcm=HandsFreeCueSignal.samples
                val attrs=AudioAttributes.Builder().setUsage(if(Build.VERSION.SDK_INT>=26)AudioAttributes.USAGE_ASSISTANT else AudioAttributes.USAGE_ASSISTANCE_SONIFICATION)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build()
                val track=AudioTrack.Builder().setAudioAttributes(attrs)
                    .setAudioFormat(AudioFormat.Builder().setSampleRate(HandsFreeCueSignal.SAMPLE_RATE).setChannelMask(AudioFormat.CHANNEL_OUT_MONO).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                    .setBufferSizeInBytes(pcm.size*2).setTransferMode(AudioTrack.MODE_STATIC).build()
                wakeLatency?.mark("cue_track_built")
                player=track
                // MODE_STATIC is not fully initialized until its first PCM write.
                check(track.state==AudioTrack.STATE_INITIALIZED || track.state==AudioTrack.STATE_NO_STATIC_DATA)
                val done=CountDownLatch(1)
                synchronized(lock){active=track;completion=done}
                track.setPlaybackPositionUpdateListener(object:AudioTrack.OnPlaybackPositionUpdateListener {
                    override fun onMarkerReached(track:AudioTrack){done.countDown()}
                    override fun onPeriodicNotification(track:AudioTrack){}
                },Handler(Looper.getMainLooper()))
                check(track.write(pcm,0,pcm.size,AudioTrack.WRITE_BLOCKING)==pcm.size)
                wakeLatency?.mark("cue_pcm_written")
                check(track.state==AudioTrack.STATE_INITIALIZED)
                check(track.setNotificationMarkerPosition(pcm.size)==AudioTrack.SUCCESS)
                check(track.setVolume(HandsFreeCueSignal.PLAYER_GAIN)==AudioTrack.SUCCESS)
                // A cancellation cannot stop the track and then race with a late play().
                phase=HandsFreeCueFailure.PLAYBACK
                val started=synchronized(lock){if(token!=generation.get())false else {track.play();true}}
                if(!started)return@execute
                // This is the local AudioTrack start call, not a measurement of acoustic output.
                playedNanos=System.nanoTime()
                startedDelay=(playedNanos-requestedAt)/1_000_000L
                if(wakeLatency!=null)playAtMs=SystemClock.elapsedRealtime()
                // Preview diagnostics only; the output device is read after play() and a failing query leaves no key.
                val deadline=System.nanoTime()+500_000_000L
                var finished=false
                while(token==generation.get() && System.nanoTime()<deadline) {
                    // Do not wait another half second when the marker is queued on
                    // a busy main looper but the playback head already reached it.
                    if(done.await(10,TimeUnit.MILLISECONDS) || observePlaybackHead(track)>=pcm.size) {
                        finished=true
                        break
                    }
                    presentedDelay(track)?.let{presentedDelayNs=it}
                }
                presentedDelay(track)?.let{presentedDelayNs=it}
                if(firstHeadDelay==null)readRoute(track)
                synchronized(lock) {
                    if(token!=generation.get())return@execute
                    if(!finished && observePlaybackHead(track)<pcm.size)failureReason=HandsFreeCueFailure.MARKER_TIMEOUT
                }
            }catch(_:InterruptedException){Thread.currentThread().interrupt();failureReason=phase}
            catch(_:Exception){failureReason=phase}
            finally {
                ready.complete()
                val cancelled=token!=generation.get()
                val finishedAtMs=if(wakeLatency!=null)SystemClock.elapsedRealtime() else 0L
                synchronized(lock){completion=null;active=null}
                try{player?.stop()}catch(_:Exception){}
                try{player?.release()}catch(_:Exception){}
                // A positive playback head is only a software observation, not speaker onset.
                startedDelay?.let{try{onStarted(it)}catch(_:RuntimeException){}}
                firstHeadDelay?.let{try{onFirstHead(it)}catch(_:RuntimeException){}}
                if(token==generation.get())failureReason?.let{try{failure(it)}catch(_:RuntimeException){}}
                wakeLatency?.cueFinished(
                    if(cancelled)"cancelled" else failureReason?.name?.lowercase() ?: "completed",
                    workerAtMs,playAtMs,headAtMs,finishedAtMs,
                    presentedDelayNs?.let{d->playAtMs?.let{p->p+d/1_000_000L}},
                    routeToken
                )
            }
        }
        return ready
    }
    fun cancel(){synchronized(lock){generation.incrementAndGet();executor.queue.clear();completion?.countDown();try{active?.stop()}catch(_:Exception){}}}
}

/** Closed output-device tokens for the cue track; unlisted or unknown types are "other", a missing route is "unknown". */
internal object HandsFreeCueRoute {
    fun token(type:Int?):String = when(type) {
        null -> "unknown"
        AudioDeviceInfo.TYPE_BUILTIN_SPEAKER, AudioDeviceInfo.TYPE_BUILTIN_SPEAKER_SAFE -> "speaker"
        AudioDeviceInfo.TYPE_BUILTIN_EARPIECE -> "earpiece"
        AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
        AudioDeviceInfo.TYPE_LINE_ANALOG, AudioDeviceInfo.TYPE_LINE_DIGITAL -> "wired"
        AudioDeviceInfo.TYPE_BLUETOOTH_A2DP, AudioDeviceInfo.TYPE_BLUETOOTH_SCO -> "bluetooth"
        AudioDeviceInfo.TYPE_USB_DEVICE, AudioDeviceInfo.TYPE_USB_HEADSET, AudioDeviceInfo.TYPE_USB_ACCESSORY -> "usb"
        AudioDeviceInfo.TYPE_HEARING_AID -> "hearing_aid"
        else -> "other"
    }
}
