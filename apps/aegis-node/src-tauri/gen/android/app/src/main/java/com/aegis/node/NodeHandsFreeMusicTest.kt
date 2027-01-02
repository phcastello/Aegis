package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import java.util.Collections
import java.util.Random
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sqrt

/**
 * "Teste com música": measures whether the owner's voice survives while music plays on the same phone.
 * This file is the platform-free sequence. Audio exists only in the arrays below, one window at a time;
 * nothing is written, logged or returned except numbers and short codes.
 */
internal enum class MusicWay(val id: String) {
    MIC("mic"),
    VOICE_RECOGNITION("voice_recognition"),
    COMMUNICATION_AEC("communication_aec"),
    COMMUNICATION_AEC_MODE("communication_aec_mode")
}

internal data class MusicAudioState(
    val mode: Int, val volume: Int, val volumeMax: Int, val muted: Boolean,
    val route: String, val playerActive: Boolean
) {
    fun toJson(): JSONObject = JSONObject().put("mode", mode).put("volume", volume).put("volumeMax", volumeMax)
        .put("muted", muted).put("route", route).put("playerActive", playerActive)
}

internal interface MusicCapture : AutoCloseable {
    /** Blocks until up to [count] samples are read; returns the number read, or 0 or less on failure. */
    fun read(buffer: ShortArray, count: Int): Int
    /** Flags the platform reports about this capture (effect enabled, silenced, ...). Never audio. */
    fun facts(): Map<String, Any>
    /** A closed code when this capture no longer measures what its way promises (silenced, effect lost, ...). */
    fun problem(): String?
}

/** One capture whose facts and problems come from live probes, so a test can drive the same code the phone runs. */
internal class ProbedCapture(
    private val source: (ShortArray, Int) -> Int,
    private val routed: () -> Int,
    private val effectActive: () -> Boolean,
    private val silenced: () -> Boolean,
    private val lost: () -> String? = { null },
    private val release: () -> Unit
) : MusicCapture {
    override fun read(buffer: ShortArray, count: Int) = source(buffer, count)
    override fun facts(): Map<String, Any> = linkedMapOf("routed" to routed(), "effect" to effectActive(), "silenced" to silenced())
    override fun problem(): String? = if (silenced()) "silenced" else lost()
    override fun close() = release()
}

/** Same rule as hands-free (NodeHandsFree.microphoneBlocked) for the audio mode: only the way's own communication mode may be on. */
internal fun musicMicrophoneBlocked(mode: Int, muted: Boolean, allowCommunication: Boolean): Boolean =
    muted || (mode != MODE_NORMAL && !(allowCommunication && mode == MODE_COMMUNICATION))

internal fun musicCallRinging(mode: Int) = mode == MODE_RINGTONE || mode == MODE_CALL

// Values of android.media.AudioManager.MODE_*, kept here so this file stays free of the platform.
private const val MODE_NORMAL = 0
private const val MODE_RINGTONE = 1
private const val MODE_CALL = 2
private const val MODE_COMMUNICATION = 3

internal sealed class MusicOpen {
    class Ready(val capture: MusicCapture) : MusicOpen()
    class Unavailable(val reason: String) : MusicOpen()
}

/** [consent] is false when the owner never allowed the playback reference; then nothing was probed. */
internal data class MusicReference(val consent: Boolean, val hits: Int, val tries: Int, val rmsDb: Double?)

internal interface MusicTestHost {
    /** Null when the test may start, otherwise a closed reason code. */
    fun readiness(): String?
    /** True while a call is ringing or answered. The way's own communication mode is not a call. */
    fun inCall(): Boolean
    fun state(): MusicAudioState
    fun reference(): MusicReference
    /** Pauses the normal hands-free listening. False when the assistant is busy. */
    fun acquireListening(): Boolean
    fun releaseListening()
    fun open(way: MusicWay): MusicOpen
    fun sleep(ms: Long)
    fun keepScreenOn(on: Boolean)
}

internal data class MusicCallScore(val detectorPeak: Float, val verifierScore: Float?, val wouldWake: Boolean)

internal interface MusicScorer : AutoCloseable {
    /** [audio] holds the prompt first and the call after it; detections before [from] belong to the prompt and are ignored. */
    fun score(audio: ShortArray, count: Int, from: Int): MusicCallScore
}

internal interface MusicDetectorPort {
    fun reset(): Boolean
    fun process(samples: ShortArray, count: Int): Long
    fun peak(): Float
}

internal interface MusicVerifierPort {
    val threshold: Float
    fun score(samples: ShortArray, count: Int, candidate: Int): Float
}

/** Runs the real detector, then the real verifier on the window around its first event, as hands-free does. */
internal class HandsFreeMusicScorer(
    private val detector: MusicDetectorPort,
    private val verifier: MusicVerifierPort?,
    private val onClose: () -> Unit = {}
) : MusicScorer {
    override fun score(audio: ShortArray, count: Int, from: Int): MusicCallScore {
        check(detector.reset()) { "detector_reset" }
        var event = -1L
        var fed = 0
        while (fed < count) {
            val n = min(BLOCK, count - fed)
            val result = detector.process(audio.copyOfRange(fed, fed + n), n)
            check(result != -2L) { "detector_inference" }
            if (result >= from && event < 0) event = result
            fed += n
        }
        val peak = detector.peak().let { if (it.isFinite()) it else 0f }
        if (event < 0) return MusicCallScore(peak, null, false)
        val at = event.toInt().coerceIn(0, count)
        val from = max(0, at - HandsFreeWakeVerifier.PRE_SAMPLES)
        val to = min(count, at + HandsFreeWakeVerifier.POST_SAMPLES)
        val checked = verifier?.score(audio.copyOfRange(from, to), to - from, at - from)
        return MusicCallScore(peak, checked, checked == null || checked >= verifier!!.threshold)
    }

    override fun close() = onClose()

    private companion object { const val BLOCK = 1280 }
}

internal class MusicStopped(val why: String) : RuntimeException(why, null, false, false)
private class MusicCaptureFailed(val code: String = "capture_failed") : RuntimeException(code, null, false, false)

internal class HandsFreeMusicTest(
    private val host: MusicTestHost,
    private val scorerProvider: () -> MusicScorer,
    private val random: Random = Random(),
    private val callsPerDistance: Int = 2,
    private val device: JSONObject = JSONObject()
) {
    internal class Call(val distance: Int, val attempt: Int, val rmsDb: Double, val peakDb: Double, val score: MusicCallScore)
    internal class WayResult(val way: MusicWay, val order: Int) {
        var unavailable: String? = null
        var facts: Map<String, Any> = emptyMap()
        var musicAloneDb: Double? = null
        var musicAlonePeakDb: Double? = null
        /** Control: the music alone, with nobody calling, went through the same detector and verifier. */
        var musicAloneWakes = false
        var playerDropped = false
        val calls = mutableListOf<Call>()
        var before: MusicAudioState? = null
        var during: MusicAudioState? = null
        var duringEnd: MusicAudioState? = null
        var after: MusicAudioState? = null
        var answer: String? = null
    }

    companion object {
        const val RATE = 16000
        const val SETTLE_SECONDS = 2
        const val MUSIC_SECONDS = 4
        /** Between two calls at the same distance. */
        const val PROMPT_SECONDS = 2
        /** When the distance changes he has to walk. */
        const val PROMPT_MOVE_SECONDS = 5
        const val CALL_SECONDS = 4
        const val PAUSE_MS = 3000L
        const val QUESTION_MS = 25000L
        val DISTANCES = listOf(1, 2, 3)
        val ANSWERS = setOf("same", "little", "much")
        const val SCHEMA = 1

        fun levels(samples: ShortArray, count: Int): Pair<Double, Double> {
            if (count <= 0) return -120.0 to -120.0
            fun db(sum: Double, n: Int) = max(-120.0, 20 * log10(max(sqrt(sum / n) / 32768.0, 1e-6)))
            var all = 0.0
            var peak = -120.0
            var block = 0.0
            var inBlock = 0
            for (i in 0 until count) {
                val square = samples[i].toDouble() * samples[i]
                all += square
                block += square
                if (++inBlock == RATE / 10 || i == count - 1) {
                    peak = max(peak, db(block, inBlock))
                    block = 0.0
                    inBlock = 0
                }
            }
            return db(all, count) to peak
        }
    }

    @Volatile var status = "ready"
        private set
    @Volatile var reason: String? = null
        private set
    @Volatile private var stepKind = "preparing"
    @Volatile private var stepDistance = 0
    @Volatile private var stepAttempt = 0
    @Volatile private var stepSeconds = 0
    @Volatile private var wayNumber = 0
    @Volatile private var cancelReason: String? = null
    @Volatile private var pendingAnswer: String? = null
    @Volatile private var asking = false
    private val results = Collections.synchronizedList(mutableListOf<WayResult>())
    private var reference: MusicReference? = null
    private var initial: MusicAudioState? = null
    private var restored: JSONObject? = null
    private var restoreFailed = false
    private var outcome = "failed"
    private var outcomeReason: String? = null
    private var watched: WayResult? = null
    private var ticks = 0
    private val totalWays = MusicWay.values().size

    fun cancel(why: String) { if (cancelReason == null) cancelReason = why }

    fun answer(value: String): Boolean {
        if (!asking || value !in ANSWERS) return false
        pendingAnswer = value
        return true
    }

    private fun checkCancelled() {
        cancelReason?.let { throw MusicStopped(it) }
        if (host.inCall()) throw MusicStopped("in_call")
    }

    private fun step(kind: String, seconds: Int = 0, distance: Int = 0, attempt: Int = 0) {
        stepKind = kind; stepSeconds = seconds; stepDistance = distance; stepAttempt = attempt
    }

    /** Blocking. Always ends with the listening, screen flag and scorer released. */
    fun run() {
        var listening = false
        var scorer: MusicScorer? = null
        try {
            status = "running"
            step("preparing")
            host.readiness()?.let { fail(it); return }
            host.keepScreenOn(true)
            reference = host.reference()
            val start = host.state().also { initial = it }
            if (!start.playerActive) { fail("no_music"); return }
            scorer = try { scorerProvider() } catch (_: Exception) { fail("no_model"); return }
            if (!host.acquireListening()) { fail("busy"); return }
            listening = true
            val order = MusicWay.values().toMutableList().also { Collections.shuffle(it, random) }
            for ((index, way) in order.withIndex()) {
                checkCancelled()
                if (index > 0) {
                    step("pause"); pause(PAUSE_MS)
                    // A call, or a muted microphone, since the last way: stop before anything touches the audio mode.
                    host.readiness()?.let { throw MusicStopped(it) }
                }
                wayNumber = index + 1
                measure(way, index, scorer)
            }
            outcome = "finished"
        } catch (stop: MusicStopped) {
            outcome = "stopped"; outcomeReason = stop.why
        } catch (_: Throwable) {
            fail("unexpected")
        } finally {
            step("finishing")
            try { scorer?.close() } catch (_: Throwable) {}
            if (listening) try { host.releaseListening() } catch (_: Throwable) { restoreFailed = true }
            try { host.keepScreenOn(false) } catch (_: Throwable) {}
            try { checkRestored() } catch (_: Throwable) { restoreFailed = true }
            // Only now: the screen stops polling at the first final status and must then see the restoration too.
            reason = outcomeReason; status = outcome
            step("done")
        }
    }

    private fun fail(code: String) { outcome = "failed"; outcomeReason = code }

    private fun checkRestored() {
        val before = initial ?: return
        val now = host.state()
        restored = JSONObject().put("mode", now.mode == before.mode).put("volume", now.volume == before.volume && now.muted == before.muted)
            .put("route", now.route == before.route).put("playerActive", now.playerActive == before.playerActive)
    }

    private fun pause(ms: Long) {
        var left = ms
        while (left > 0) { checkCancelled(); host.sleep(min(100, left)); left -= 100 }
    }

    private fun measure(way: MusicWay, order: Int, scorer: MusicScorer) {
        val result = WayResult(way, order)
        results.add(result)
        watched = result
        result.before = host.state()
        step("opening")
        try {
            when (val open = host.open(way)) {
                is MusicOpen.Unavailable -> result.unavailable = open.reason
                is MusicOpen.Ready -> open.capture.use { capture -> record(capture, result, scorer) }
            }
        } catch (lost: MusicCaptureFailed) {
            result.unavailable = lost.code
            result.calls.clear()
        }
        result.after = host.state()
        ask(result)
    }

    private fun record(capture: MusicCapture, result: WayResult, scorer: MusicScorer) {
        try {
            step("settle", SETTLE_SECONDS)
            read(capture, SETTLE_SECONDS, keep = false)
            result.during = host.state()
            step("music", MUSIC_SECONDS)
            val music = read(capture, MUSIC_SECONDS, keep = true)
            levels(music, music.size).let { result.musicAloneDb = it.first; result.musicAlonePeakDb = it.second }
            result.musicAloneWakes = scorer.score(music, music.size, 0).wouldWake
            for (distance in DISTANCES) for (attempt in 1..callsPerDistance) {
                val lead = if (attempt == 1) PROMPT_MOVE_SECONDS else PROMPT_SECONDS
                step("prompt", lead, distance, attempt)
                // The detector hears the prompt too, as in real listening; only the call window counts.
                val prompt = read(capture, lead, keep = true)
                step("call", CALL_SECONDS, distance, attempt)
                val window = read(capture, CALL_SECONDS, keep = true)
                val (rms, peak) = levels(window, window.size)
                result.calls.add(Call(distance, attempt, rms, peak, scorer.score(prompt + window, prompt.size + window.size, prompt.size)))
            }
            result.duringEnd = host.state()
        } finally {
            // Read again at the end: the first read can come before the platform reports the recording.
            try { result.facts = capture.facts() } catch (_: RuntimeException) {}
        }
    }

    private fun read(capture: MusicCapture, seconds: Int, keep: Boolean): ShortArray {
        val total = seconds * RATE
        val out = ShortArray(if (keep) total else 0)
        val chunk = ShortArray(1280)
        var done = 0
        while (done < total) {
            checkCancelled()
            val n = capture.read(chunk, min(chunk.size, total - done))
            if (n <= 0) throw MusicCaptureFailed()
            capture.problem()?.let { throw MusicCaptureFailed(it) }
            if (++ticks % 12 == 0 && !host.state().playerActive) watched?.playerDropped = true
            if (keep) System.arraycopy(chunk, 0, out, done, n)
            done += n
            stepSeconds = (total - done + RATE - 1) / RATE
        }
        return out
    }

    private fun ask(result: WayResult) {
        step("question")
        pendingAnswer = null
        asking = true
        try {
            var left = QUESTION_MS
            while (left > 0 && pendingAnswer == null) { checkCancelled(); host.sleep(100); left -= 100 }
            result.answer = pendingAnswer ?: "none"
        } finally { asking = false }
    }

    /** What the screen needs while the test runs. No results here. */
    fun progress(): JSONObject = JSONObject().put("status", status).put("reason", reason ?: JSONObject.NULL)
        .put("step", JSONObject().put("kind", stepKind).put("secondsLeft", stepSeconds).put("distance", stepDistance)
            .put("attempt", stepAttempt).put("attempts", callsPerDistance).put("way", wayNumber).put("ways", totalWays))

    private fun number(value: Double) = Math.round(value * 10) / 10.0
    private fun score(value: Float) = Math.round(value * 1000) / 1000.0

    private fun change(way: WayResult): JSONObject {
        val a = way.before
        val b = way.during
        val c = way.duringEnd
        if (a == null || b == null) return JSONObject()
        val inside = listOfNotNull(b, c)
        return JSONObject()
            .put("modeChanged", inside.any { it.mode != a.mode })
            .put("volumeChanged", inside.any { it.volume != a.volume || it.muted != a.muted })
            .put("routeChanged", inside.any { it.route != a.route })
            .put("playerStopped", a.playerActive && (way.playerDropped || inside.any { !it.playerActive }))
    }

    /** Numbers and closed codes only. Safe to store and to send. */
    fun result(): JSONObject {
        val mic = results.firstOrNull { it.way == MusicWay.MIC }?.musicAloneDb
        val ways = JSONArray()
        for (way in results.toList()) {
            val calls = JSONArray()
            for (call in way.calls) calls.put(JSONObject().put("distance", call.distance).put("attempt", call.attempt)
                .put("rmsDb", number(call.rmsDb)).put("peakDb", number(call.peakDb))
                .put("detectorPeak", score(call.score.detectorPeak))
                .put("verifierScore", call.score.verifierScore?.let { score(it) } ?: JSONObject.NULL)
                .put("wouldWake", call.score.wouldWake))
            ways.put(JSONObject().put("way", way.way.id).put("order", way.order + 1)
                .put("unavailable", way.unavailable ?: JSONObject.NULL)
                .put("facts", JSONObject(way.facts))
                .put("musicAloneDb", way.musicAloneDb?.let { number(it) } ?: JSONObject.NULL)
                .put("musicAlonePeakDb", way.musicAlonePeakDb?.let { number(it) } ?: JSONObject.NULL)
                .put("musicAloneWakes", way.musicAloneWakes)
                // Negative: this way hears less of the music than the present capture does.
                .put("musicVsMicDb", if (way.musicAloneDb != null && mic != null) number(way.musicAloneDb!! - mic) else JSONObject.NULL)
                .put("calls", calls)
                .put("before", way.before?.toJson() ?: JSONObject.NULL)
                .put("during", way.during?.toJson() ?: JSONObject.NULL)
                .put("after", way.after?.toJson() ?: JSONObject.NULL)
                .put("changes", change(way))
                .put("answer", way.answer ?: JSONObject.NULL))
        }
        val ref = reference
        return JSONObject().put("schemaVersion", SCHEMA).put("status", status).put("reason", reason ?: JSONObject.NULL)
            .put("device", device).put("callsPerDistance", callsPerDistance)
            .put("reference", if (ref == null) JSONObject.NULL else JSONObject().put("consent", ref.consent)
                .put("hits", ref.hits).put("tries", ref.tries).put("rmsDb", ref.rmsDb?.let { number(it) } ?: JSONObject.NULL))
            .put("restored", restored ?: JSONObject.NULL).put("restoreFailed", restoreFailed)
            .put("ways", ways)
    }
}
