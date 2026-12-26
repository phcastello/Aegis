package com.aegis.node

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioManager
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator

/**
 * "Zero" for hands-free output. Muted counts as zero at any index. Index 0 is zero.
 * Index 1 is not: the call stream of many phones has a minimum of 1 and is still audible.
 * shortcut: the hold reads STREAM_MUSIC, the same stream as the existing media-volume
 * probe; the duplex call route may use another stream, verify on a device.
 */
internal const val HANDSFREE_VOLUME_POLL_MS = 250L
/** Two pulses of 250 ms and one 150 ms gap are 650 ms; 300 ms of tail follows them. */
internal const val HANDSFREE_VIBRATION_SUPPRESS_MS = 950L

internal object HandsFreeVolumeZero {
    /** null means unreadable: the caller behaves as today and never holds. */
    fun of(muted: Boolean?, index: Int?): Boolean? = when {
        muted == true -> true
        index == null -> null
        index <= 0 -> true
        else -> false
    }

    fun read(manager: AudioManager, stream: Int): Boolean? = try {
        of(manager.isStreamMute(stream), manager.getStreamVolume(stream))
    } catch (_: Exception) {
        null
    }
}

/**
 * One instance per answer. Holds her speech while the output reads zero, and gives up
 * after [GIVE_UP_MS] of continuous zero. Vibration fires at most once per instance.
 */
internal class HandsFreeOutputHold(
    private val readZero: () -> Boolean?,
    private val now: () -> Long,
    private val onHeld: (Boolean) -> Unit,
    private val onVibrate: () -> Unit,
    private val onGaveUp: () -> Unit
) {
    private var held = false
    private var gaveUp = false
    private var zeroReads = 0
    private var heldSince = 0L
    private var vibrated = false

    val isHeld: Boolean get() = held
    val isOver: Boolean get() = gaveUp

    /** One volume read. The first sound holds on one zero read; later polls need two. */
    fun sample(firstSound: Boolean = false) {
        if (gaveUp) return
        if (readZero() != true) {
            zeroReads = 0
            if (held) { held = false; onHeld(false) }
            return
        }
        zeroReads++
        if (!held) {
            if (zeroReads < (if (firstSound) 1 else 2)) return
            held = true
            heldSince = now()
            onHeld(true)
            if (!vibrated) { vibrated = true; onVibrate() }
        } else if (now() - heldSince >= GIVE_UP_MS) {
            gaveUp = true
            onGaveUp()
        }
    }

    companion object {
        const val GIVE_UP_MS = 45_000L
    }
}

/** Two strong pulses through the vibrator only: no sound, no volume change, no system dialog. */
internal object HandsFreeHaptics {
    fun twoStrongPulses(context: Context) {
        val vibrator = context.getSystemService(Vibrator::class.java) ?: return
        if (!vibrator.hasVibrator()) return
        val timings = longArrayOf(0, 250, 150, 250)
        if (Build.VERSION.SDK_INT < 26) {
            @Suppress("DEPRECATION") vibrator.vibrate(timings, -1)
            return
        }
        val amplitudes = if (vibrator.hasAmplitudeControl()) intArrayOf(0, 255, 0, 255) else intArrayOf(0, -1, 0, -1)
        // USAGE_ALARM keeps the pulses in silent ringer mode; the system vibration switch still wins.
        val attributes = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM).build()
        vibrator.vibrate(VibrationEffect.createWaveform(timings, amplitudes, -1), attributes)
    }
}
