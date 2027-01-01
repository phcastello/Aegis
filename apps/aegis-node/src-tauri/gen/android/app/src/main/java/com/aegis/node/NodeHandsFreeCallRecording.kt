package com.aegis.node

import org.json.JSONObject
import java.util.UUID
import kotlin.math.min

/** One call ("Aegis" or other speech), the whole window as heard, with the labels the owner chose before the block. */
internal class CallClip(val id: String, val situation: String, val speaker: String, val withCall: Boolean,
    val level: Double, val pcm: ShortArray)

/** What the owner chose for a block. [withCall] is true for the word "Aegis" and false for other things. */
internal class CallPlan(val situation: String, val speaker: String, val withCall: Boolean, val target: Int) {
    companion object {
        val SITUATIONS = listOf("near", "far", "other_room", "tv_on", "shower", "fan", "quiet_voice", "sleepy", "hurry", "street", "other")
        val SPEAKERS = listOf("me", "other_man", "woman")
        const val MAX_TARGET = 50
        fun valid(situation: String, speaker: String, target: Int) =
            situation in SITUATIONS && speaker in SPEAKERS && target in 1..MAX_TARGET
    }
}

/**
 * "Gravar chamadas": one block of calls in one situation. The owner is asked by a short vibration (never a sound,
 * which would enter the recording), the engine waits for the motor to stop, and only then keeps the window.
 * The microphone is the one the wake word listening uses ([MusicWay.MIC]); the normal listening is paused for the whole run.
 * [startAt] counts the calls already saved, so a paused block continues where it stopped.
 */
internal class HandsFreeCallRecording(
    private val host: MusicTestHost,
    private val session: String,
    private val plan: CallPlan,
    private val startAt: Int,
    private val collectionOn: () -> Boolean,
    private val vibrate: () -> Unit,
    private val save: (CallClip) -> Boolean,
    private val onDone: (Int) -> Unit = {}
) {
    companion object {
        const val RATE = HandsFreeMusicTest.RATE
        const val READY_SECONDS = 5
        /** The 0.2 s motor pulse plus its tail: thrown away, so the buzz never enters the clip. */
        const val WAIT_MS = 500
        /** Kept before the "Agora" cue: the earliest natural reaction (0.2 s after it) still has about 1 s of silence before the word. */
        const val LEAD_SECONDS = 1
        /** The whole window is sent as it was heard, no cutting: lead, a slow reaction (up to 0.7 s), a word of up to 1 s and at least 1 s after. */
        const val WINDOW_SECONDS = 4
        const val REST_SECONDS = 2

        fun clipId(session: String, n: Int): String = UUID.nameUUIDFromBytes("guided_call:$session:$n".toByteArray()).toString()
    }

    @Volatile var status = "ready"
        private set
    @Volatile var reason: String? = null
        private set
    @Volatile var done = startAt.coerceIn(0, plan.target)
        private set
    @Volatile private var stepKind = "preparing"
    @Volatile private var stepSeconds = 0
    @Volatile private var cancelReason: String? = null

    fun cancel(why: String) { if (cancelReason == null) cancelReason = why }

    private fun checkCancelled() {
        cancelReason?.let { throw MusicStopped(it) }
        if (host.inCall()) throw MusicStopped("in_call")
    }

    private fun step(kind: String, seconds: Int = 0) { stepKind = kind; stepSeconds = seconds }

    /** Blocking. Always ends with the listening and the screen flag released. */
    fun run() {
        var listening = false
        var outcome = "failed"
        var why: String? = null
        try {
            status = "running"
            step("preparing")
            host.readiness()?.let { why = it; return }
            if (!collectionOn()) { why = "no_collection"; return }
            host.keepScreenOn(true)
            if (!host.acquireListening()) { why = "busy"; return }
            listening = true
            when (val open = host.open(MusicWay.MIC)) {
                is MusicOpen.Unavailable -> why = open.reason
                is MusicOpen.Ready -> open.capture.use { recordBlock(it) }.also { outcome = "finished" }
            }
        } catch (stop: MusicStopped) {
            outcome = "stopped"; why = stop.why
        } catch (_: Throwable) {
            why = "unexpected"
        } finally {
            step("finishing")
            if (listening) try { host.releaseListening() } catch (_: Throwable) {}
            try { host.keepScreenOn(false) } catch (_: Throwable) {}
            reason = why; status = outcome
            step("done")
        }
    }

    private fun recordBlock(capture: MusicCapture) {
        read(capture, READY_SECONDS * RATE, kind = "ready")
        while (done < plan.target) {
            step("rest", REST_SECONDS)
            read(capture, REST_SECONDS * RATE, kind = "rest")
            vibrate()
            read(capture, WAIT_MS * RATE / 1000, kind = "ask")
            val window = ShortArray(WINDOW_SECONDS * RATE)
            read(capture, LEAD_SECONDS * RATE, into = window, at = 0, kind = "lead")
            read(capture, window.size - LEAD_SECONDS * RATE, into = window, at = LEAD_SECONDS * RATE, kind = "call")
            val level = HandsFreeMusicTest.levels(window, window.size).first
            val clip = CallClip(clipId(session, done), plan.situation, plan.speaker, plan.withCall, Math.round(level * 10) / 10.0, window)
            if (!save(clip)) throw MusicStopped("storage_full")
            done++
            onDone(done)
        }
    }

    /** Reads [total] samples; with [into] they are kept from [at], otherwise thrown away. */
    private fun read(capture: MusicCapture, total: Int, kind: String, into: ShortArray? = null, at: Int = 0) {
        step(kind, (total + RATE - 1) / RATE)
        val chunk = ShortArray(1280)
        var got = 0
        while (got < total) {
            checkCancelled()
            val n = capture.read(chunk, min(chunk.size, total - got))
            if (n <= 0) throw MusicStopped("capture_failed")
            capture.problem()?.let { throw MusicStopped(it) }
            if (into != null) System.arraycopy(chunk, 0, into, at + got, n)
            got += n
            if (kind != "ask") stepSeconds = (total - got + RATE - 1) / RATE
        }
    }

    /** What the screen needs while it runs. Never audio. */
    fun progress(): JSONObject = JSONObject().put("status", status).put("reason", reason ?: JSONObject.NULL)
        .put("step", JSONObject().put("kind", stepKind).put("secondsLeft", stepSeconds))
        .put("record", JSONObject().put("done", done).put("target", plan.target).put("situation", plan.situation)
            .put("speaker", plan.speaker).put("withCall", plan.withCall))
}
