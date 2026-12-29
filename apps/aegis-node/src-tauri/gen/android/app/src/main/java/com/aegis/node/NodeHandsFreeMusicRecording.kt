package com.aegis.node

import org.json.JSONObject
import java.util.UUID
import kotlin.math.min

/** One short recording, already cut to what is kept. [withCall] is false for the music-only example. */
internal class MusicClip(val id: String, val block: Int, val distance: Int, val kind: String, val level: Double,
    val withCall: Boolean, val pcm: ShortArray)

/**
 * "Gravar chamadas com música": 30 calls in 3 blocks, always with the way measured in "Teste com música"
 * (the maker's canceller in call mode). Only a short piece of each call is kept, as 16 kHz mono PCM.
 * The listening is paused for the whole run and always comes back. [done] counts the calls already saved,
 * so a paused run continues where it stopped.
 */
internal class HandsFreeMusicRecording(
    private val host: MusicTestHost,
    private val session: String,
    private val startAt: Int,
    private val collectionOn: () -> Boolean,
    private val save: (MusicClip) -> Unit,
    private val onDone: (Int) -> Unit = {}
) {
    companion object {
        const val RATE = HandsFreeMusicTest.RATE
        const val BLOCKS = 3
        const val PER_BLOCK = 10
        const val TOTAL = BLOCKS * PER_BLOCK
        const val SETTLE_SECONDS = 2
        const val MUSIC_SECONDS = 3
        const val PROMPT_SECONDS = 2
        const val CALL_SECONDS = 4
        /** Time to change the music before each block. */
        const val BLOCK_SECONDS = 12
        /** Same size the server accepts for one wake sample (2.2 s). */
        const val KEEP_SAMPLES = 35200
        val KINDS = listOf("calm", "singing", "heavy")
        val DISTANCES = HandsFreeMusicTest.DISTANCES

        fun kindOf(block: Int) = KINDS[(block - 1).coerceIn(0, KINDS.size - 1)]
        fun distanceOf(index: Int) = DISTANCES[index % DISTANCES.size]

        /** The [KEEP_SAMPLES] around the loudest tenth of a second, so the voice stays in and the silence mostly goes. */
        fun cut(pcm: ShortArray): ShortArray {
            if (pcm.size <= KEEP_SAMPLES) return pcm.copyOf()
            val step = RATE / 10
            var best = 0
            var bestSum = -1.0
            var at = 0
            while (at < pcm.size) {
                val end = min(pcm.size, at + step)
                var sum = 0.0
                for (i in at until end) sum += pcm[i].toDouble() * pcm[i]
                if (sum > bestSum) { bestSum = sum; best = (at + end) / 2 }
                at = end
            }
            val from = (best - KEEP_SAMPLES / 2).coerceIn(0, pcm.size - KEEP_SAMPLES)
            return pcm.copyOfRange(from, from + KEEP_SAMPLES)
        }

        fun clipId(session: String, n: Int): String = UUID.nameUUIDFromBytes("music_aec:$session:$n".toByteArray()).toString()
    }

    @Volatile var status = "ready"
        private set
    @Volatile var reason: String? = null
        private set
    @Volatile var done = startAt.coerceIn(0, TOTAL)
        private set
    @Volatile private var stepKind = "preparing"
    @Volatile private var stepSeconds = 0
    @Volatile private var cancelReason: String? = null
    private var ticks = 0

    fun cancel(why: String) { if (cancelReason == null) cancelReason = why }

    private fun checkCancelled() {
        cancelReason?.let { throw MusicStopped(it) }
        if (host.inCall()) throw MusicStopped("in_call")
    }

    private fun step(kind: String, seconds: Int = 0, distance: Int = 0) { stepKind = kind; stepSeconds = seconds; stepDistance = distance }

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
            for (block in (done / PER_BLOCK + 1)..BLOCKS) {
                checkCancelled()
                if (done % PER_BLOCK == 0) countdown(BLOCK_SECONDS)
                host.readiness()?.let { throw MusicStopped(it) }
                if (!host.state().playerActive) { why = "no_music"; return }
                when (val open = host.open(MusicWay.COMMUNICATION_AEC_MODE)) {
                    is MusicOpen.Unavailable -> { why = open.reason; return }
                    is MusicOpen.Ready -> open.capture.use { recordBlock(it, block) }
                }
            }
            outcome = "finished"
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

    private fun countdown(seconds: Int) {
        step("block", seconds, distanceOf(done))
        var left = seconds * 10
        while (left > 0) {
            checkCancelled(); host.sleep(100); left--
            stepSeconds = (left + 9) / 10
        }
    }

    private fun recordBlock(capture: MusicCapture, block: Int) {
        step("settle", SETTLE_SECONDS)
        read(capture, SETTLE_SECONDS, keep = false)
        var music: MusicClip? = null
        if (done % PER_BLOCK == 0) {
            step("music", MUSIC_SECONDS)
            val pcm = read(capture, MUSIC_SECONDS, keep = true)
            music = clip(100 + block, block, distanceOf(done), pcm, false)
        }
        while (done < block * PER_BLOCK) {
            val distance = distanceOf(done)
            step("prompt", PROMPT_SECONDS, distance)
            read(capture, PROMPT_SECONDS, keep = false)
            step("call", CALL_SECONDS, distance)
            val window = read(capture, CALL_SECONDS, keep = true)
            save(clip(done, block, distance, window, true))
            music?.let { save(it); music = null }
            done++
            onDone(done)
        }
    }

    private fun clip(n: Int, block: Int, distance: Int, pcm: ShortArray, withCall: Boolean): MusicClip {
        val level = HandsFreeMusicTest.levels(pcm, pcm.size).first
        return MusicClip(clipId(session, n), block, distance, kindOf(block), Math.round(level * 10) / 10.0, withCall, cut(pcm))
    }

    @Volatile private var stepDistance = 0

    private fun read(capture: MusicCapture, seconds: Int, keep: Boolean): ShortArray {
        val total = seconds * RATE
        val out = ShortArray(if (keep) total else 0)
        val chunk = ShortArray(1280)
        var got = 0
        while (got < total) {
            checkCancelled()
            val n = capture.read(chunk, min(chunk.size, total - got))
            if (n <= 0) throw MusicStopped("capture_failed")
            capture.problem()?.let { throw MusicStopped(it) }
            if (keep) System.arraycopy(chunk, 0, out, got, n)
            got += n
            stepSeconds = (total - got + RATE - 1) / RATE
        }
        return out
    }

    /** What the screen needs while it runs. Never audio. */
    fun progress(): JSONObject = JSONObject().put("status", status).put("reason", reason ?: JSONObject.NULL)
        .put("step", JSONObject().put("kind", stepKind).put("secondsLeft", stepSeconds).put("distance", stepDistance)
            .put("attempt", done % PER_BLOCK + 1).put("attempts", PER_BLOCK).put("way", done / PER_BLOCK + 1).put("ways", BLOCKS))
        .put("record", JSONObject().put("done", done).put("total", TOTAL)
            .put("block", min(BLOCKS, done / PER_BLOCK + 1)).put("kind", kindOf(min(BLOCKS, done / PER_BLOCK + 1))))
}
