package com.aegis.node

import android.app.Activity
import android.content.Context
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.os.Build
import okhttp3.Call
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID
import java.util.concurrent.TimeUnit

/** The phone side of the "Teste de eco": her voice from the owner's server, played from memory. Nothing is written but what the engine keeps. */
internal class AndroidEchoHost(private val context: Context, activity: Activity?, private val base: AndroidMusicTestHost = AndroidMusicTestHost(context, activity)) :
    EchoHost, MusicTestHost by base {
    private var track: AudioTrack? = null
    @Volatile private var aborted = false
    @Volatile private var call: Call? = null

    /** Cancel or leaving the screen while her voice is being fetched: the download ends now, not when its timeout runs out. */
    override fun abortReading() { aborted = true; call?.cancel() }

    override fun speakerOutput(): Boolean? = if (Build.VERSION.SDK_INT < 33) null else
        handsFreeMediaSpeakerAnticipated(context.getSystemService(android.media.AudioManager::class.java), handsFreeSpeechMediaAttributes())

    override fun reading(): EchoReading? = NodeEchoTest.reading ?: fetch()?.also { NodeEchoTest.reading = it }

    private fun fetch(): EchoReading? {
        val session = NodeNativeSession.read(context) ?: return null
        val client = NodeHandsFreeBackend.transport.newBuilder().callTimeout(120, TimeUnit.SECONDS).build()
        fun part(name: String): ShortArray? = if (aborted) null else try {
            val request = Request.Builder().url(session.origin.trimEnd('/') + "/api/nodes/me/echo-tests/reading/" + name)
                .header("Authorization", "AegisNode ${session.credential}").build()
            client.newCall(request).also { call = it; if (aborted) it.cancel() }.execute().use { response ->
                val bytes = response.body?.bytes()
                if (response.code != 200 || bytes == null || bytes.size < 2 || bytes.size % 2 != 0 || bytes.size > 24_000 * 2 * 180 || response.header("X-Aegis-Sample-Rate") != "24000") null
                else {
                    val pcm = ShortArray(bytes.size / 2)
                    ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asShortBuffer().get(pcm)
                    echoResample(pcm)
                }
            }
        } catch (_: Exception) { null }
        return EchoReading(part("alone") ?: return null, part("phrases") ?: return null, part("tv") ?: return null)
    }

    override fun play(pcm: ShortArray) {
        stopPlaying()
        val next = AudioTrack.Builder().setAudioAttributes(handsFreeSpeechMediaAttributes())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(HandsFreeEchoTest.RATE).setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setBufferSizeInBytes(pcm.size * 2).setTransferMode(AudioTrack.MODE_STATIC).build()
        check(next.write(pcm, 0, pcm.size) == pcm.size)
        track = next
        next.play()
    }

    override fun stopPlaying() {
        track?.let { try { it.stop() } catch (_: RuntimeException) {}; it.release() }
        track = null
    }
}

/** Single entry point for the "Teste de eco" screen. One way at a time; never starts by itself. */
internal object NodeEchoTest {
    private class Run(val engine: HandsFreeEchoTest, val thread: Thread)

    private const val PREFS = "aegis-echo-test-v1"
    @Volatile private var run: Run? = null
    /** Her voice is fetched once per process: the three ways read the same words. */
    @Volatile var reading: EchoReading? = null

    /** Starting a way (first time or "Refazer") is a new recording session: the clip ids come from it, and the server refuses an id it already has. */
    internal fun sessionFor(startingWay: Boolean, current: String?, fresh: () -> String = { UUID.randomUUID().toString() }) =
        if (startingWay || current == null) fresh() else current

    /** What the screen may say about the upload. The last answer alone is not enough: a later 204 must not hide a refused clip, nor "sent" stand while clips still wait. */
    internal fun sendStatus(status: String, pending: Int, rejected: Int) =
        if (rejected > 0) "rejected" else if (status == "sent" && pending > 0) "waiting" else status

    fun alive() = run?.thread?.isAlive == true
    fun cancel(why: String) { run?.engine?.cancel(why) }
    fun join() { run?.let { if (it.thread !== Thread.currentThread()) it.thread.join(4000) } }

    private fun stages(prefs: android.content.SharedPreferences) = JSONObject().also { out ->
        for (way in EchoWay.values()) out.put(way.id, prefs.getInt("stages_" + way.id, 0))
    }

    fun state(context: Context): String {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val dataset = NodeWakeDataset.get(context)
        val queue = dataset.snapshot()
        val out = run?.engine?.progress() ?: JSONObject().put("status", "idle").put("reason", JSONObject.NULL)
        if (!out.has("echo")) EchoWay.of(prefs.getString("way", null))?.let {
            out.put("echo", JSONObject().put("way", it.id).put("stage", prefs.getInt("stages_" + it.id, 0)))
        }
        return out.put("stages", stages(prefs)).put("collection", dataset.epoch != null).put("kept", dataset.kept(true).size)
            .put("waiting", queue.optInt("pendingEvents"))
            .put("sendStatus", sendStatus(queue.optString("status"), queue.optInt("pendingEvents"), queue.optInt("rejectedEvents"))).toString()
    }

    /** Starts [payload]'s way from its first stage, or continues the paused way (empty payload). */
    @Synchronized fun start(activity: Activity, payload: String): String {
        val context = activity.applicationContext
        if (alive() || NodeHandsFreeMusicTest.busy() || NodeCallRecord.alive()) return state(context)
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val given = JSONObject(payload)
        if (given.has("way")) {
            val chosen = EchoWay.of(given.optString("way")) ?: return state(context)
            val edit = prefs.edit().putString("way", chosen.id).putInt("stages_" + chosen.id, 0)
            edit.putString("session", sessionFor(true, prefs.getString("session", null)))
            edit.apply()
        }
        val way = EchoWay.of(prefs.getString("way", null)) ?: return state(context)
        val session = sessionFor(false, prefs.getString("session", null))
        val dataset = NodeWakeDataset.get(context)
        val epoch = dataset.epoch
        val engine = HandsFreeEchoTest(AndroidEchoHost(context, activity), session, way, prefs.getInt("stages_" + way.id, 0),
            { dataset.epoch != null }, { clip -> save(dataset, epoch, session, clip) }) { prefs.edit().putInt("stages_" + way.id, it).apply() }
        val thread = Thread(engine::run, "AegisEchoTest").apply { isDaemon = true }
        run = Run(engine, thread)
        thread.start()
        return state(context)
    }

    private fun save(dataset: NodeWakeDataset, epoch: String?, session: String, clip: EchoClip): Boolean {
        if (epoch == null) return false
        // One group for all the clips of one way in one session: the analysis reads a way as a whole.
        val group = UUID.nameUUIDFromBytes(("group:echo:$session:${clip.way}").toByteArray()).toString()
        val meta = JSONObject().put("origin", "echo_test").put("activatedAt", java.time.OffsetDateTime.now().toString())
            .put("groupId", group).put("echoWay", clip.way).put("echoPart", clip.part)
        clip.phrase?.let { meta.put("phrase", it) }
        clip.momentMs?.let { meta.put("momentMs", it) }
        return dataset.keep(WakeDatasetClip(epoch, 0L, clip.pcm, meta, clip.id, clip.reference),
            KeptCall(clip.id, clip.way, clip.part, true, System.currentTimeMillis(), clip.level, clip.phrase ?: "", echo = true))
    }

    fun pause(context: Context): String { cancel("paused"); join(); return state(context) }

    /** Forgets the progress. The clips already recorded stay for review. */
    fun end(context: Context): String {
        cancel("stopped"); join()
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().clear().apply()
        run = null
        return state(context)
    }

    fun list(context: Context): String {
        val rows = JSONArray()
        for (c in NodeWakeDataset.get(context).kept(true))
            rows.put(JSONObject().put("id", c.id).put("way", c.situation).put("part", c.speaker).put("phrase", c.block)
                .put("at", c.at).put("level", c.level))
        return JSONObject().put("clips", rows).toString()
    }

    fun clip(context: Context, payload: String): String {
        val id = JSONObject(payload).optString("id")
        val dataset = NodeWakeDataset.get(context)
        return JSONObject().put("wav", if (dataset.echoIds().contains(id)) dataset.keptAudio(id) ?: JSONObject.NULL else JSONObject.NULL).toString()
    }

    /** [payload] has an id, or "all" (every echo clip, never the others). */
    fun discard(context: Context, payload: String): String {
        val id = JSONObject(payload).optString("id")
        val dataset = NodeWakeDataset.get(context)
        val mine = dataset.echoIds()
        dataset.discardKept(if (id == "all") mine else listOf(id).filter { it in mine })
        return state(context)
    }

    fun send(context: Context): String { NodeWakeDataset.get(context).let { it.releaseKept(it.echoIds()) }; return state(context) }
}
