package com.aegis.node

import android.app.Activity
import android.content.Context
import android.os.VibrationEffect
import android.os.Vibrator
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

/**
 * "Gravar chamadas": runs one block and hands each clip to the private kept list of the sample collection.
 * Clips wait on the phone, review included, until the owner sends them; only then do they use the normal upload.
 */
internal object NodeCallRecord {
    private class Run(val engine: HandsFreeCallRecording, val thread: Thread)

    private const val PREFS = "aegis-call-record-v1"
    @Volatile private var run: Run? = null

    fun alive() = run?.thread?.isAlive == true
    fun cancel(why: String) { run?.engine?.cancel(why) }
    fun join() { run?.let { if (it.thread !== Thread.currentThread()) it.thread.join(4000) } }

    private fun plan(prefs: android.content.SharedPreferences): CallPlan? {
        val situation = prefs.getString("situation", null) ?: return null
        val speaker = prefs.getString("speaker", null) ?: return null
        val target = prefs.getInt("target", 0)
        return if (CallPlan.valid(situation, speaker, target)) CallPlan(situation, speaker, prefs.getBoolean("withCall", true), target) else null
    }

    fun state(context: Context): String {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val dataset = NodeWakeDataset.get(context)
        val out = run?.engine?.progress() ?: JSONObject().put("status", "idle").put("reason", JSONObject.NULL)
        plan(prefs)?.let { if (!out.has("record")) out.put("record", JSONObject().put("done", prefs.getInt("done", 0)).put("target", it.target)
            .put("situation", it.situation).put("speaker", it.speaker).put("withCall", it.withCall)) }
        val queue = dataset.snapshot()
        return out.put("collection", dataset.epoch != null).put("kept", dataset.kept(false).size)
            .put("waiting", queue.optInt("pendingEvents")).put("sendStatus", queue.optString("status")).toString()
    }

    /** Starts a new block from [payload] or continues the paused one (empty payload). Progress survives a restart of the app. */
    @Synchronized fun start(activity: Activity, payload: String): String {
        val context = activity.applicationContext
        if (alive() || NodeHandsFreeMusicTest.busy()) return state(context)
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val given = JSONObject(payload)
        if (given.has("situation")) {
            val situation = given.optString("situation"); val speaker = given.optString("speaker"); val target = given.optInt("target", 20)
            if (!CallPlan.valid(situation, speaker, target)) return state(context)
            prefs.edit().clear().putString("session", UUID.randomUUID().toString()).putString("situation", situation)
                .putString("speaker", speaker).putBoolean("withCall", given.optBoolean("withCall", true)).putInt("target", target).putInt("done", 0).apply()
        }
        val plan = plan(prefs) ?: return state(context)
        val session = prefs.getString("session", null) ?: return state(context)
        val dataset = NodeWakeDataset.get(context)
        val epoch = dataset.epoch
        val engine = HandsFreeCallRecording(AndroidMusicTestHost(context, activity), session, plan, prefs.getInt("done", 0),
            { dataset.epoch != null }, { vibrate(context) }, { clip -> save(dataset, epoch, session, clip) }) { prefs.edit().putInt("done", it).apply() }
        val thread = Thread(engine::run, "AegisCallRecording").apply { isDaemon = true }
        run = Run(engine, thread)
        thread.start()
        return state(context)
    }

    private fun vibrate(context: Context) {
        context.getSystemService(Vibrator::class.java)?.vibrate(VibrationEffect.createOneShot(200, VibrationEffect.DEFAULT_AMPLITUDE))
    }

    private fun save(dataset: NodeWakeDataset, epoch: String?, session: String, clip: CallClip): Boolean {
        if (epoch == null) return false
        val at = System.currentTimeMillis()
        val group = UUID.nameUUIDFromBytes(("group:" + clip.id).toByteArray()).toString()
        val meta = JSONObject().put("origin", "guided_call").put("activatedAt", java.time.OffsetDateTime.now().toString())
            .put("groupId", group).put("situation", clip.situation).put("speaker", clip.speaker).put("withCall", clip.withCall)
        return dataset.keep(WakeDatasetClip(epoch, 0L, clip.pcm, meta, clip.id), KeptCall(clip.id, clip.situation, clip.speaker, clip.withCall, at, clip.level, session))
    }

    fun pause(context: Context): String { cancel("paused"); join(); return state(context) }

    /** Forgets the block. The clips already recorded stay for review. */
    fun end(context: Context): String {
        cancel("stopped"); join()
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().clear().apply()
        run = null
        return state(context)
    }

    fun list(context: Context): String {
        val rows = JSONArray()
        for (c in NodeWakeDataset.get(context).kept(false))
            rows.put(JSONObject().put("id", c.id).put("situation", c.situation).put("speaker", c.speaker)
                .put("withCall", c.withCall).put("at", c.at).put("level", c.level).put("block", c.block))
        return JSONObject().put("clips", rows).toString()
    }

    fun clip(context: Context, payload: String): String =
        JSONObject().put("wav", NodeWakeDataset.get(context).keptAudio(JSONObject(payload).optString("id")) ?: JSONObject.NULL).toString()

    /** [payload] has an id, or "all". */
    fun discard(context: Context, payload: String): String {
        val id = JSONObject(payload).optString("id")
        val dataset = NodeWakeDataset.get(context)
        dataset.discardKept(if (id == "all") null else listOf(id), dataset.echoIds())
        return state(context)
    }

    fun send(context: Context): String { NodeWakeDataset.get(context).let { it.releaseKept(except = it.echoIds()) }; return state(context) }
}
