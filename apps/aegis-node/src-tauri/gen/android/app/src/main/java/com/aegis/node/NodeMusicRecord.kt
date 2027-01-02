package com.aegis.node

import android.app.Activity
import android.content.Context
import org.json.JSONObject
import java.util.UUID

/** "Gravar chamadas com música": runs the recording and hands each short clip to the private sample collection. */
internal object NodeMusicRecord {
    private class Run(val engine: HandsFreeMusicRecording, val thread: Thread)

    private const val PREFS = "aegis-music-record-v1"
    @Volatile private var run: Run? = null

    fun alive() = run?.thread?.isAlive == true
    fun forget() { run = null }
    fun cancel(why: String) { run?.engine?.cancel(why) }
    fun join() { run?.let { if (it.thread !== Thread.currentThread()) it.thread.join(4000) } }
    fun state(): String? = run?.engine?.progress()?.put("mode", "record")?.put("send", "idle")?.toString()

    /** Starts or continues. Progress survives a pause and a restart of the app. Null when it is already running. */
    @Synchronized fun start(activity: Activity): String? {
        if (alive()) return null
        val context = activity.applicationContext
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val session = prefs.getString("session", null) ?: UUID.randomUUID().toString().also { prefs.edit().putString("session", it).apply() }
        val dataset = NodeWakeDataset.get(context)
        val engine = HandsFreeMusicRecording(AndroidMusicTestHost(context, activity), session, prefs.getInt("done", 0),
            { dataset.epoch != null }, { save(dataset, it) }) {
            if (it >= HandsFreeMusicRecording.TOTAL) prefs.edit().clear().apply() else prefs.edit().putInt("done", it).apply()
        }
        val thread = Thread(engine::run, "AegisMusicRecording").apply { isDaemon = true }
        run = Run(engine, thread)
        thread.start()
        return state()
    }

    private fun save(dataset: NodeWakeDataset, clip: MusicClip) {
        val epoch = dataset.epoch ?: return
        val group = UUID.nameUUIDFromBytes(("group:" + clip.id).toByteArray()).toString()
        val meta = JSONObject().put("origin", "music_aec").put("activatedAt", java.time.OffsetDateTime.now().toString())
            .put("groupId", group).put("block", clip.block).put("distance", clip.distance).put("musicKind", clip.kind)
            .put("level", clip.level).put("withCall", clip.withCall)
        dataset.persist(WakeDatasetClip(epoch, 0L, clip.pcm, meta, clip.id))
    }

    /** Forgets the progress: the next recording starts again with a new session. */
    fun end(context: Context) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().clear().apply()
        run = null
    }
}
