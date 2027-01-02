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

internal const val HANDSFREE_VOLUME_SETTLE_MS = 600L

internal object HandsFreeVolumeZero {
    /** null means unreadable: the caller behaves as today and never holds. */
    fun of(muted: Boolean?, index: Int?): Boolean? = level(muted, index)?.let { it == 0 }

    /** Media level: 0 when muted or at index 0, the index otherwise, null when unreadable. */
    fun level(muted: Boolean?, index: Int?): Int? = when {
        muted == true -> 0
        index == null -> null
        else -> maxOf(index, 0)
    }

    fun read(manager: AudioManager, stream: Int): Int? = try {
        level(manager.isStreamMute(stream), manager.getStreamVolume(stream))
    } catch (_: Exception) {
        null
    }
}

/**
 * Decides when a hold ends: the media volume is above zero and has stayed the same or grown
 * for [settleMs] after its last change, read at least twice, so he can finish turning it up.
 */
internal class HandsFreeVolumeRelease(private val settleMs: Long = HANDSFREE_VOLUME_SETTLE_MS) {
    private var last: Int? = null
    private var changedAt = 0L
    private var reads = 0

    fun reset() { last = null; reads = 0 }

    /** One audible reading (level above zero). True when the volume has settled. */
    fun settled(level: Int, now: Long): Boolean {
        if (level != last) { last = level; changedAt = now; reads = 1; return false }
        reads++
        return reads >= 2 && now - changedAt >= settleMs
    }
}

/**
 * One instance per answer. Holds her speech while the media output reads zero and lets it go
 * only when the volume is really up and settled; gives up after [GIVE_UP_MS] of continuous
 * zero. Vibration fires at most once per instance.
 */
internal class HandsFreeOutputHold(
    private val readLevel: () -> Int?,
    private val now: () -> Long,
    private val onHeld: (Boolean) -> Unit,
    private val onVibrate: () -> Unit,
    private val onGaveUp: () -> Unit,
    /** Metrics hook, no content: kind is "hold", "change" or "release", level the media level. */
    private val onVolume: (kind: String, level: Int) -> Unit = { _, _ -> },
    private val release: HandsFreeVolumeRelease = HandsFreeVolumeRelease()
) {
    private var held = false
    private var gaveUp = false
    private var zeroReads = 0
    private var heldSince = 0L
    private var vibrated = false
    private var reported = 0

    val isHeld: Boolean get() = held
    val isOver: Boolean get() = gaveUp

    private fun giveUpIfDue() {
        if (now() - heldSince >= GIVE_UP_MS) {
            gaveUp = true
            onGaveUp()
        }
    }

    /** One volume read. The first sound holds on one zero read; later polls need two. */
    fun sample(firstSound: Boolean = false) {
        if (gaveUp) return
        val level = readLevel()
        if (level == null) {
            // An unreadable value never ends a hold that is already on.
            if (held) giveUpIfDue() else zeroReads = 0
            return
        }
        if (held && level != reported) { reported = level; onVolume("change", level) }
        if (level > 0) {
            zeroReads = 0
            if (held && release.settled(level, now())) {
                held = false; release.reset(); onHeld(false); onVolume("release", level)
            }
            return
        }
        release.reset()
        zeroReads++
        if (!held) {
            if (zeroReads < (if (firstSound) 1 else 2)) return
            held = true
            reported = 0
            heldSince = now()
            onHeld(true)
            onVolume("hold", 0)
            if (!vibrated) { vibrated = true; onVibrate() }
        } else {
            giveUpIfDue()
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
