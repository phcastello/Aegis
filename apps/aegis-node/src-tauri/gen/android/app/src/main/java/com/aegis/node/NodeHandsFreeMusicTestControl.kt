package com.aegis.node

import android.app.Activity
import android.content.Context
import android.os.Build
import org.json.JSONObject
import java.util.UUID

/** Single entry point for the "Teste com música" screen. One test at a time; never starts by itself. */
internal object NodeHandsFreeMusicTest {
    private class Run(val engine: HandsFreeMusicTest, val thread: Thread, val id: String = UUID.randomUUID().toString())

    @Volatile private var run: Run? = null
    @Volatile private var sendStatus = "idle"
    @Volatile private var sendBody: String? = null

    internal fun scorer(context: Context): MusicScorer {
        val pack = HandsFreeModel.readPackage(context) ?: error("model_missing")
        var handle = 0L
        var verifier: HandsFreeWakeVerifier? = null
        try {
            handle = MicroWakeWordNative.create(pack.wakeModel)
            check(handle != 0L) { "model_runtime_incompatible" }
            verifier = pack.verifier?.let { HandsFreeWakeVerifier(it.melModel, it.embeddingModel, it.keywordModel, it.seedEmbedding, it.threshold) }
        } catch (error: Throwable) {
            verifier?.close(); if (handle != 0L) MicroWakeWordNative.destroy(handle); pack.close(); throw error
        }
        val detector = object : MusicDetectorPort {
            override fun reset() = MicroWakeWordNative.reset(handle)
            override fun process(samples: ShortArray, count: Int) = MicroWakeWordNative.process(handle, samples, count)
            override fun peak() = MicroWakeWordNative.peakScore(handle)
        }
        val checker = verifier?.let { v ->
            object : MusicVerifierPort {
                override val threshold = v.threshold
                override fun score(samples: ShortArray, count: Int, candidate: Int) = v.score(samples, count, candidate)
            }
        }
        return HandsFreeMusicScorer(detector, checker) { verifier?.close(); MicroWakeWordNative.destroy(handle); pack.close() }
    }

    fun busy() = run?.thread?.isAlive == true || NodeMusicRecord.alive() || NodeEchoTest.alive()

    @Synchronized fun record(activity: Activity): String {
        if (run?.thread?.isAlive == true || NodeCallRecord.alive() || NodeEchoTest.alive()) return state()
        return NodeMusicRecord.start(activity) ?: state()
    }

    @Synchronized fun recordEnd(context: Context): String { stop(); NodeMusicRecord.end(context); return state() }

    @Synchronized fun start(activity: Activity): String {
        if (run?.thread?.isAlive == true || NodeMusicRecord.alive() || NodeCallRecord.alive() || NodeEchoTest.alive()) return state()
        NodeMusicRecord.forget()
        sendStatus = "idle"; sendBody = null
        val device = JSONObject().put("sdk", Build.VERSION.SDK_INT).put("model", Build.MODEL.take(40))
        val engine = HandsFreeMusicTest(AndroidMusicTestHost(activity.applicationContext, activity), { scorer(activity.applicationContext) }, device = device)
        val thread = Thread(engine::run, "AegisMusicTest").apply { isDaemon = true }
        run = Run(engine, thread)
        thread.start()
        return state()
    }

    fun answer(payload: String): String {
        run?.engine?.answer(JSONObject(payload).optString("answer"))
        return state()
    }

    /** The owner pressed stop, left the app or the screen went off. Waits for the restoration. */
    fun stop(why: String = "stopped", wait: Boolean = true): String {
        val current = run
        current?.engine?.cancel(why)
        NodeMusicRecord.cancel(why)
        NodeCallRecord.cancel(why)
        NodeEchoTest.cancel(why)
        if (wait && current != null && current.thread !== Thread.currentThread()) current.thread.join(4000)
        if (wait) { NodeMusicRecord.join(); NodeCallRecord.join(); NodeEchoTest.join() }
        return state()
    }

    fun state(): String {
        NodeMusicRecord.state()?.let { return it }
        val current = run ?: return JSONObject().put("status", "idle").put("send", sendStatus).toString()
        val out = current.engine.progress().put("send", sendStatus)
        if (current.engine.status in setOf("finished", "stopped", "failed")) {
            val result = current.engine.result()
            out.put("result", result).put("sendable", result.getJSONArray("ways").length() > 0)
        }
        return out.toString()
    }

    @Synchronized fun send(context: Context): String {
        val current = run
        if (current == null || current.thread.isAlive || sendStatus == "sending" || sendStatus == "sent") return state()
        val session = NodeNativeSession.read(context)
        if (session == null) { sendStatus = "failed"; return state() }
        val body = sendBody ?: current.engine.result().toString().also { sendBody = it }
        sendStatus = "sending"
        Thread({
            val code = MusicTestUpload.send(NodeHandsFreeBackend.transport, session.origin, session.credential, current.id, body)
            sendStatus = if (code == 204) "sent" else "failed"
        }, "AegisMusicTestSend").apply { isDaemon = true }.start()
        return state()
    }
}
