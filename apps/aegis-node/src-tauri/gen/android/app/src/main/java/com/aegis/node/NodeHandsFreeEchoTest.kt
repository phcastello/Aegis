package com.aegis.node

import org.json.JSONObject
import java.util.UUID
import kotlin.math.min

/** The three ways of "Teste de eco": how the phone is heard while her voice plays. [capture] is the microphone path opened for it. */
internal enum class EchoWay(val id: String, val capture: MusicWay, val speaker: Boolean) {
    /** The shipped conversation path: communication mode and the maker's canceller. */
    SPEAKER_BUILTIN("speaker_builtin", MusicWay.COMMUNICATION_AEC_MODE, true),
    /** The microphone the listening uses, plain. The app's own canceller is judged afterwards from the reference. */
    SPEAKER_OWN("speaker_own", MusicWay.MIC, true),
    HEADPHONES("headphones", MusicWay.MIC, false);

    companion object { fun of(id: String?) = values().firstOrNull { it.id == id } }
}

/** What she reads, already at 16 kHz: the same samples that are played are stored as the reference. */
internal class EchoReading(val alone: ShortArray, val phrases: ShortArray, val tv: ShortArray)

/**
 * One recording. [pcm] is what the microphone heard and [reference] what was played, with the same length: sample i of each is the
 * same instant, as commanded (the analysis finds the small rest of the delay). For a phrase, [momentMs] is when the line appeared.
 */
internal class EchoClip(val id: String, val way: String, val part: String, val phrase: String?, val momentMs: Int?,
    val level: Double, val pcm: ShortArray, val reference: ShortArray)

internal interface EchoHost : MusicTestHost {
    /** True when her voice will come out of the phone's speaker, false for anything else, null when this Android cannot tell. */
    fun speakerOutput(): Boolean?
    /** Blocking. Null when the server could not give her voice. */
    fun reading(): EchoReading?
    /** Starts playing at once and returns; the reading is played to its end unless [stopPlaying] comes first. */
    fun play(pcm: ShortArray)
    fun stopPlaying()
    /** Ends a [reading] that is still being fetched (it then returns null). Called from another thread, on cancel. */
    fun abortReading() {}
}

/** 24 kHz to 16 kHz by linear interpolation; plenty for a reference that is only compared with a 16 kHz microphone. */
internal fun echoResample(pcm24: ShortArray): ShortArray {
    val out = ShortArray(pcm24.size * 2 / 3)
    for (i in out.indices) {
        val at = i * 1.5
        val low = at.toInt()
        val high = min(low + 1, pcm24.size - 1)
        out[i] = (pcm24[low] + (pcm24[high] - pcm24[low]) * (at - low)).toInt().toShort()
    }
    return out
}

/**
 * "Teste de eco", one way at a time: 60 s of only her voice, 12 lines the owner says over her, and 20 s with the TV on.
 * Nothing starts by itself. The microphone is opened as [way] says, her voice is played from the same samples that are kept
 * as the reference, and the normal listening is paused for the whole run and always comes back.
 * [startStage] counts the stages already done (0 alone, 1 phrases, 2 TV), so a paused way continues where it stopped.
 * The TV stage waits for the owner: when the run reaches it from an earlier stage it ends as "waiting" with the reason "tv".
 */
internal class HandsFreeEchoTest(
    private val host: EchoHost,
    private val session: String,
    private val way: EchoWay,
    private val startStage: Int,
    private val collectionOn: () -> Boolean,
    private val save: (EchoClip) -> Boolean,
    private val onStage: (Int) -> Unit = {}
) {
    companion object {
        const val RATE = HandsFreeMusicTest.RATE
        const val READY_SECONDS = 3
        const val ALONE_SECONDS = 60
        const val TV_SECONDS = 20
        /** Each line gets 3 s: 0.5 s of her voice alone, then the line appears and there are 2.5 s to say it. */
        const val LEAD_MS = 500
        const val SLOT_MS = 3000
        const val STAGES = 3
        val PHRASES = listOf("aham", "nossa_que_legal", "para", "nao_e_terca", "e_amanha", "hum", "serio", "espera", "nao_e_quarta", "e_depois", "aham", "para")

        fun clipId(session: String, way: String, part: String, n: Int): String =
            UUID.nameUUIDFromBytes("echo_test:$session:$way:$part:$n".toByteArray()).toString()
    }

    @Volatile var status = "ready"
        private set
    @Volatile var reason: String? = null
        private set
    @Volatile var stage = startStage.coerceIn(0, STAGES)
        private set
    @Volatile private var stepKind = "preparing"
    @Volatile private var stepSeconds = 0
    @Volatile private var stepIndex = 0
    @Volatile private var cancelReason: String? = null

    fun cancel(why: String) { if (cancelReason == null) cancelReason = why; host.abortReading() }

    private fun checkCancelled() {
        cancelReason?.let { throw MusicStopped(it) }
        if (host.inCall()) throw MusicStopped("in_call")
    }

    private fun step(kind: String, seconds: Int = 0, index: Int = 0) { stepKind = kind; stepSeconds = seconds; stepIndex = index }

    /** Blocking. Always ends with her voice stopped, the listening and the screen flag released. */
    fun run() {
        var listening = false
        var outcome = "failed"
        var why: String? = null
        try {
            status = "running"
            step("preparing")
            host.readiness()?.let { why = it; return }
            if (!collectionOn()) { why = "no_collection"; return }
            host.speakerOutput()?.let { if (it != way.speaker) { why = if (way.speaker) "need_speaker" else "need_headphones"; return } }
            host.keepScreenOn(true)
            if (!host.acquireListening()) { why = "busy"; return }
            listening = true
            checkCancelled()
            val reading = host.reading() ?: run { checkCancelled(); why = "reading_unavailable"; return }
            when (val open = host.open(way.capture)) {
                is MusicOpen.Unavailable -> why = open.reason
                is MusicOpen.Ready -> {
                    outcome = open.capture.use { recordWay(it, reading) }
                    if (outcome == "waiting") why = "tv"
                }
            }
        } catch (stop: MusicStopped) {
            outcome = "stopped"; why = stop.why
        } catch (_: Throwable) {
            why = "unexpected"
        } finally {
            step("finishing")
            try { host.stopPlaying() } catch (_: Throwable) {}
            if (listening) try { host.releaseListening() } catch (_: Throwable) {}
            try { host.keepScreenOn(false) } catch (_: Throwable) {}
            reason = why; status = outcome
            step("done")
        }
    }

    private fun recordWay(capture: MusicCapture, reading: EchoReading): String {
        while (stage < STAGES) {
            if (stage == 2 && startStage < 2) return "waiting"
            when (stage) {
                0 -> whole(capture, "alone", reading.alone, ALONE_SECONDS)
                1 -> phrases(capture, reading.phrases)
                else -> whole(capture, "tv", reading.tv, TV_SECONDS)
            }
            stage++
            onStage(stage)
        }
        return "finished"
    }

    private fun whole(capture: MusicCapture, part: String, voice: ShortArray, seconds: Int) {
        read(capture, READY_SECONDS * RATE, kind = "ready")
        val window = ShortArray(seconds * RATE)
        host.play(voice)
        read(capture, window.size, kind = part, into = window, at = 0)
        host.stopPlaying()
        keep(part, 0, null, null, window, voice, 0)
    }

    private fun phrases(capture: MusicCapture, voice: ShortArray) {
        read(capture, READY_SECONDS * RATE, kind = "ready")
        val slot = SLOT_MS * RATE / 1000
        val lead = LEAD_MS * RATE / 1000
        host.play(voice)
        for ((i, phrase) in PHRASES.withIndex()) {
            val window = ShortArray(slot)
            read(capture, lead, kind = "lead", into = window, at = 0, index = i + 1)
            read(capture, slot - lead, kind = "line", into = window, at = lead, index = i + 1, phrase = phrase)
            keep("phrase", i, phrase, LEAD_MS, window, voice, i * slot)
        }
        host.stopPlaying()
    }

    private fun keep(part: String, n: Int, phrase: String?, momentMs: Int?, window: ShortArray, voice: ShortArray, from: Int) {
        val reference = ShortArray(window.size) { voice.getOrElse(from + it) { 0 } }
        val level = HandsFreeMusicTest.levels(window, window.size).first
        val clip = EchoClip(clipId(session, way.id, part, n), way.id, part, phrase, momentMs, Math.round(level * 10) / 10.0, window, reference)
        if (!save(clip)) throw MusicStopped("storage_full")
    }

    /** Reads [total] samples; with [into] they are kept from [at], otherwise thrown away. */
    private fun read(capture: MusicCapture, total: Int, kind: String, into: ShortArray? = null, at: Int = 0, index: Int = 0, phrase: String? = null) {
        step(kind, (total + RATE - 1) / RATE, index)
        linePhrase = phrase
        val chunk = ShortArray(640)
        var got = 0
        while (got < total) {
            checkCancelled()
            val n = capture.read(chunk, min(chunk.size, total - got))
            if (n <= 0) throw MusicStopped("capture_failed")
            capture.problem()?.let { throw MusicStopped(it) }
            if (into != null) System.arraycopy(chunk, 0, into, at + got, n)
            got += n
            stepSeconds = (total - got + RATE - 1) / RATE
        }
    }

    @Volatile private var linePhrase: String? = null

    /** What the screen needs while it runs. Never audio. */
    fun progress(): JSONObject = JSONObject().put("status", status).put("reason", reason ?: JSONObject.NULL)
        .put("step", JSONObject().put("kind", stepKind).put("secondsLeft", stepSeconds).put("index", stepIndex)
            .put("phrase", if (stepKind == "line") linePhrase ?: JSONObject.NULL else JSONObject.NULL)
            // The line after the one on screen, so it can be read in advance (during the short lead it is the line about to appear).
            .put("next", (if (stepKind == "lead") PHRASES.getOrNull(stepIndex - 1) else if (stepKind == "line") PHRASES.getOrNull(stepIndex) else null) ?: JSONObject.NULL))
        .put("echo", JSONObject().put("way", way.id).put("stage", stage))
}
