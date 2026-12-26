package com.aegis.node

import android.content.Context
import android.media.AudioManager
import android.media.session.MediaSession
import android.media.session.PlaybackState
import android.media.VolumeProvider
import android.os.Handler
import android.os.Looper
import android.view.KeyEvent

/**
 * Port for the platform media session that makes the volume keys reach her answer.
 * In MODE_IN_COMMUNICATION AudioService sends every key to the call stream (getActiveStreamType),
 * and with the screen off or nothing playing the key is dropped. A remote-volume session that
 * reports "playing" is the default volume session in any mode; its adjustments come back to us.
 */
internal interface HandsFreeVolumeSessionPort {
    fun open()
    fun close()
}

/**
 * `active` is true while an answer is in flight (the panel window handles the keys then).
 * The media session exists only while the zero-volume hold is on: a session takes over the
 * headset media buttons, so it must not outlive the hold. Idempotent and always closable.
 */
internal class HandsFreeVolumeKeys(private val port: HandsFreeVolumeSessionPort) {
    @Volatile var active = false
        private set
    private var open = false

    @Synchronized fun begin() { active = true }

    @Synchronized fun hold(on: Boolean) {
        if (on) {
            if (!active || open) return
            open = true
            try { port.open() } catch (_: Exception) { open = false }
        } else closeSession()
    }

    @Synchronized fun end() {
        active = false
        closeSession()
    }

    private fun closeSession() {
        if (!open) return
        open = false
        try { port.close() } catch (_: Exception) { }
    }

    companion object {
        /** ADJUST_RAISE or ADJUST_LOWER for a volume key press; null for anything else. */
        fun direction(event: KeyEvent): Int? {
            if (event.action != KeyEvent.ACTION_DOWN) return null
            return when (event.keyCode) {
                KeyEvent.KEYCODE_VOLUME_UP -> AudioManager.ADJUST_RAISE
                KeyEvent.KEYCODE_VOLUME_DOWN -> AudioManager.ADJUST_LOWER
                else -> null
            }
        }

        /** The only volume change the app makes: his key press, on the media stream. */
        fun adjustMedia(manager: AudioManager, direction: Int) =
            manager.adjustStreamVolume(AudioManager.STREAM_MUSIC, direction, AudioManager.FLAG_SHOW_UI)
    }
}

internal class HandsFreeMediaSessionPort(private val context: Context) : HandsFreeVolumeSessionPort {
    private var session: MediaSession? = null

    override fun open() {
        val manager = context.getSystemService(AudioManager::class.java)
        val created = MediaSession(context, "aegis-volume-keys")
        session = created
        // A callback is required: MediaSession.dispatchAdjustVolume posts to onAdjustVolume only when one is set.
        // No metadata, so no player card on the lock screen.
        created.setCallback(object : MediaSession.Callback() {}, Handler(Looper.getMainLooper()))
        created.setPlaybackToRemote(object : VolumeProvider(VOLUME_CONTROL_RELATIVE, 1, 0) {
            override fun onAdjustVolume(direction: Int) {
                if (direction != 0) HandsFreeVolumeKeys.adjustMedia(manager, direction)
            }
        })
        created.setPlaybackState(PlaybackState.Builder().setState(PlaybackState.STATE_PLAYING, 0, 1f).build())
        created.isActive = true
    }

    override fun close() {
        val value = session ?: return
        session = null
        value.isActive = false
        value.release()
    }
}
