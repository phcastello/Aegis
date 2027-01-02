package com.aegis.node

import android.app.Activity
import android.content.Context
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.audiofx.AcousticEchoCanceler
import android.media.audiofx.AudioEffect
import android.os.Build
import android.os.SystemClock
import android.view.WindowManager
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.util.UUID
import kotlin.math.max

/** Sends the finished numbers to the owner's own server with the node credential that already exists. */
internal object MusicTestUpload {
    /** HTTP status of the PUT, or -1 when the request could not be made. */
    fun send(client: OkHttpClient, origin: String, credential: String, id: String, body: String): Int = try {
        val request = Request.Builder().url(origin.trimEnd('/') + "/api/nodes/me/music-tests/" + id)
            .header("Authorization", "AegisNode $credential")
            .put(body.toRequestBody("application/json".toMediaType())).build()
        client.newCall(request).execute().use { it.code }
    } catch (_: Exception) { -1 }
}

@Suppress("MissingPermission")
internal class AndroidMusicTestHost(private val context: Context, private val activity: Activity?) : MusicTestHost {
    private val manager = context.getSystemService(AudioManager::class.java)
    private val lease = UUID.randomUUID().toString()

    override fun readiness(): String? = when {
        !NodeHandsFree.permission(context) -> "no_permission"
        manager.isMicrophoneMute -> "microphone_muted"
        manager.mode != AudioManager.MODE_NORMAL -> "in_call"
        else -> null
    }

    override fun inCall() = musicCallRinging(manager.mode)

    override fun state(): MusicAudioState {
        val route = StringBuilder("media=").append(handsFreeMediaSpeakerAnticipated(manager, handsFreeSpeechMediaAttributes()))
        if (Build.VERSION.SDK_INT >= 31) route.append(";comm=").append(manager.communicationDevice?.type ?: -1)
        else route.append(";speakerphone=").append(manager.isSpeakerphoneOn)
        return MusicAudioState(manager.mode, manager.getStreamVolume(AudioManager.STREAM_MUSIC),
            manager.getStreamMaxVolume(AudioManager.STREAM_MUSIC), manager.isStreamMute(AudioManager.STREAM_MUSIC),
            route.toString(), manager.isMusicActive)
    }

    override fun reference(): MusicReference {
        // Only if he already allowed it. This never asks, and the lease below stops the reference afterwards.
        if (!NodeExternalPlaybackReference.state().optBoolean("session")) return MusicReference(false, 0, 0, null)
        val frame = ShortArray(320)
        var hits = 0
        var best: Double? = null
        repeat(TRIES) {
            if (NodeExternalPlaybackReference.copyFrame(System.nanoTime() - 10_000_000L, frame)) {
                hits++
                val level = HandsFreeMusicTest.levels(frame, frame.size).first
                best = max(best ?: level, level)
            }
            SystemClock.sleep(100)
        }
        return MusicReference(true, hits, TRIES, best)
    }

    override fun acquireListening() = NodeHandsFree.runtime(context).manualAcquire(lease, "music_test")
    override fun releaseListening() = NodeHandsFree.runtime(context).manualRelease(lease)
    override fun sleep(ms: Long) = Thread.sleep(ms)

    override fun keepScreenOn(on: Boolean) {
        val window = activity?.window ?: return
        activity.runOnUiThread {
            if (on) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
    }

    override fun open(way: MusicWay): MusicOpen = try {
        when (way) {
            MusicWay.MIC -> plain(MediaRecorder.AudioSource.MIC)
            MusicWay.VOICE_RECOGNITION -> plain(MediaRecorder.AudioSource.VOICE_RECOGNITION)
            MusicWay.COMMUNICATION_AEC -> communication()
            MusicWay.COMMUNICATION_AEC_MODE -> withMode()
        }
    } catch (_: RuntimeException) { MusicOpen.Unavailable("open_failed") }

    private fun record(source: Int, privacySensitive: Boolean?): AudioRecord {
        val minimum = AudioRecord.getMinBufferSize(16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        check(minimum > 0)
        val builder = AudioRecord.Builder().setAudioSource(source)
            .setAudioFormat(AudioFormat.Builder().setSampleRate(16000)
                .setChannelMask(AudioFormat.CHANNEL_IN_MONO).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setBufferSizeInBytes(max(minimum, 12800))
        if (privacySensitive != null && Build.VERSION.SDK_INT >= 30) builder.setPrivacySensitive(privacySensitive)
        if (Build.VERSION.SDK_INT >= 31) builder.setContext(context)
        return builder.build()
    }

    private fun started(record: AudioRecord): Boolean {
        if (record.state != AudioRecord.STATE_INITIALIZED) return false
        record.startRecording()
        return record.recordingState == AudioRecord.RECORDSTATE_RECORDING
    }

    private fun plain(source: Int): MusicOpen {
        val record = record(source, null)
        val ok = try { started(record) } catch (error: RuntimeException) { record.release(); throw error }
        if (!ok) { record.release(); return MusicOpen.Unavailable("record_unavailable") }
        return MusicOpen.Ready(capture(record, { false }) { record.release() })
    }

    /** Maker's echo canceller on VOICE_COMMUNICATION, with the audio mode left alone. */
    private fun communication(): MusicOpen {
        if (Build.VERSION.SDK_INT < 30) return MusicOpen.Unavailable("sdk_too_old")
        if (!AcousticEchoCanceler.isAvailable()) return MusicOpen.Unavailable("no_aec")
        val record = record(MediaRecorder.AudioSource.VOICE_COMMUNICATION, false)
        var effect: AcousticEchoCanceler? = null
        var ready = false
        try {
            if (!started(record)) return MusicOpen.Unavailable("record_unavailable")
            val created = AcousticEchoCanceler.create(record.audioSessionId) ?: return MusicOpen.Unavailable("no_aec")
            effect = created
            // The generic Android canceller is not the maker's; the hands-free path refuses it too.
            if (created.descriptor.uuid == AOSP_AEC || !created.hasControl()) return MusicOpen.Unavailable("no_maker_aec")
            if (created.setEnabled(true) != AudioEffect.SUCCESS || !created.enabled) return MusicOpen.Unavailable("aec_not_enabled")
            ready = true
            val on = { created.hasControl() && created.enabled }
            return MusicOpen.Ready(capture(record, on, { if (on()) null else "effect_lost" }) { created.release(); record.release() })
        } finally {
            if (!ready) { effect?.release(); record.release() }
        }
    }

    /** The shipped path: communication mode, speaker, VOICE_COMMUNICATION and the maker's canceller. */
    private fun withMode(): MusicOpen {
        var why = "mode_unavailable"
        val audio = HandsFreeConversationAudio.tryOpen(context, { allow -> musicMicrophoneBlocked(manager.mode, manager.isMicrophoneMute, allow) }, {}, onUnavailable = { why = it })
            ?: return MusicOpen.Unavailable(why)
        val ok = try { started(audio.record) } catch (error: RuntimeException) { audio.close(); throw error }
        if (!ok) { audio.close(); return MusicOpen.Unavailable("record_unavailable") }
        return MusicOpen.Ready(capture(audio.record, { audio.usable() }, { audio.unavailableReason() }) { audio.close() })
    }

    private fun capture(record: AudioRecord, effectActive: () -> Boolean, lost: () -> String? = { null }, release: () -> Unit) = ProbedCapture(
        source = { buffer, count -> record.read(buffer, 0, count) },
        routed = { record.routedDevice?.type ?: -1 },
        effectActive = effectActive,
        // Android delivers zeros while another app or a call holds the microphone; read() keeps returning counts.
        silenced = { Build.VERSION.SDK_INT >= 29 && record.activeRecordingConfiguration?.isClientSilenced == true },
        lost = lost,
        release = { try { record.stop() } catch (_: RuntimeException) {}; release() }
    )

    private companion object {
        const val TRIES = 10
        val AOSP_AEC: UUID = UUID.fromString("bb392ec0-8d4d-11e0-a896-0002a5d5c51b")
    }
}
