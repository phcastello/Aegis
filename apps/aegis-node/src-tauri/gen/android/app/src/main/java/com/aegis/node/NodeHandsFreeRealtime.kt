package com.aegis.node

import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString.Companion.toByteString
import org.json.JSONObject
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** What the word check needs from a transcription; a fake in tests. */
internal interface HandsFreeWordSource : AutoCloseable {
    fun append(samples: ShortArray, count: Int)
    /** Asks for the text of the audio sent since the last commit; the answer arrives through the open callback. */
    fun commit()
    fun failed(): Boolean
    /** True once the server accepted the session; a stalled connection never becomes ready. */
    fun ready(): Boolean
}

/** One capture attempt. Never exposes partial text as a command. No passive connection. */
internal class HandsFreeRealtimeTranscription(
    private val transport: OkHttpClient,
    private val identity: NodeNativeSession.Session,
    private val checkIdentity: () -> Unit,
    val requestId: String = UUID.randomUUID().toString(),
    private val trace: HandsFreeTurnLatency? = null,
    private val finalTimeoutMilliseconds: Long = 12000,
    private val checkActive: () -> Unit = {},
    private val onPartial: (String) -> Unit = {},
    /** Word-check session (mode=check): literal text, several commits; every answer goes here and the caller never keeps it. */
    private val onAnswer: ((String) -> Unit)? = null,
    /** Long speech: the text so far of a checkpoint that asked for the direction check. The caller judges it and never keeps it. */
    private val onCheckpoint: ((String) -> Unit)? = null,
    /** Early look: how many words came since the previous look, null when the server heard nothing new from the provider. Only a count, never text. */
    private val onLook: ((Int?) -> Unit)? = null
) : HandsFreeWordSource {
    private val checkMode = onAnswer != null
    private var commitsSent = 0
    private var answered = 0
    private val lock = Any()
    private val completed = CountDownLatch(1)
    private var socket: WebSocket? = null
    private var failed = false
    private var closed = false
    private var committed = false
    private var ready = false
    private var longSpeech = false
    private var looks = false
    private var looksSent = 0
    private var looksAnswered = 0
    private var lookedWords = 0
    private var keptText: String? = null
    private val checkpointJudges = ArrayDeque<Boolean>()
    private var totalBytes = 0L
    private var finalText: String? = null
    private var failCause: String? = null
    private val partialDisplay=HandsFreePartialDisplayLimiter()
    private fun displayPartial(value:String) { try { onPartial(value) } catch (_:Exception) { /* Presentation cannot fail STT. */ } }
    // OkHttp's pre-connect queue is bounded here too, independently of its 16 MiB cap.
    private val pending = ArrayDeque<ByteArray>()
    private var pendingBytes = 0

    init {
        checkIdentity()
        trace?.transcription(requestId); trace?.mark("stt_realtime_connect_started")
        val request = Request.Builder().url(identity.origin + "/api/voice/transcriptions/realtime?transcriptionRequestId=" + requestId +
            if (checkMode) "&mode=check" else "")
            .header("Authorization", "AegisNode ${identity.credential}")
            .header("Cache-Control", "no-store")
            .apply { trace?.let { header("X-Aegis-Turn-Id", it.turnId) } }.build()
        socket = transport.newWebSocket(request, object : WebSocketListener() {
            override fun onMessage(webSocket: WebSocket, text: String) {
                try {
                    checkIdentity(); checkActive(); require(text.length <= 65536)
                    val event = JSONObject(text)
                    require(event.optString("transcriptionRequestId") == requestId)
                    // Called after the lock is released: the capture thread holds the long speech while it asks for a look (which takes this lock).
                    var looked = false; var lookFresh: Int? = null
                    synchronized(lock) {
                        if (closed || failed || finalText != null) return
                        when (event.getString("type")) {
                            "ready" -> {
                                check(!ready); ready = true
                                // An older server never says it: the capture then stays at 20 s.
                                longSpeech = !checkMode && event.optBoolean("longSpeech", false)
                                // Only a server that says it counts words is asked to; an older one is never sent a message it would close on.
                                looks = longSpeech && event.optBoolean("looks", false)
                                trace?.mark("stt_realtime_ready")
                                while (pending.isNotEmpty()) {
                                    val bytes = pending.removeFirst(); pendingBytes -= bytes.size
                                    try { check(webSocket.send(bytes.toByteString())) } finally { bytes.fill(0) }
                                }
                                if (committed) check(webSocket.send("{\"type\":\"commit\"}"))
                            }
                            "partial" -> if(ready && !checkMode) partialDisplay.offer(event.getString("text"))?.let{displayPartial(it)}
                            "text" -> {
                                check(checkMode && ready && event.getInt("commit") == ++answered && answered <= commitsSent)
                                try { onAnswer?.invoke(event.getString("text")) } catch (_: Exception) { /* The check cannot fail STT. */ }
                            }
                            "checkpoint" -> {
                                check(!checkMode && ready && checkpointJudges.isNotEmpty())
                                val judge = checkpointJudges.removeFirst()
                                if (judge) try { onCheckpoint?.invoke(if (event.optBoolean("skipped", false)) "" else event.getString("text")) } catch (_: Exception) { /* The check cannot fail STT. */ }
                            }
                            "look" -> {
                                check(!checkMode && ready && looksAnswered < looksSent)
                                looksAnswered++; looked = true
                                if (!event.isNull("words")) {
                                    val total = event.getInt("words")
                                    lookFresh = (total - lookedWords).coerceAtLeast(0); lookedWords = total
                                }
                            }
                            "final" -> {
                                check(!checkMode && committed && finalText == null)
                                finalText = event.getString("text")
                                partialDisplay.clear();displayPartial("")
                                completed.countDown()
                                trace?.mark("stt_response_received")
                            }
                            "error" -> failLocked("server_error")
                            else -> error("invalid_stt_event")
                        }
                    }
                    if (looked) try { onLook?.invoke(lookFresh) } catch (_: Exception) { /* The look cannot fail STT. */ }
                } catch (error: Exception) { fail(sttFailureCause(error, "protocol_error")) }
            }
            override fun onFailure(webSocket: WebSocket, error: Throwable, response: Response?) { fail("socket_failure") }
            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                synchronized(lock) { if (finalText == null) failLocked("socket_closed") }
            }
        })
    }

    override fun append(samples: ShortArray, count: Int) {
        require(count in 0..samples.size)
        synchronized(lock) {
            if (closed || failed) return
            try {
                checkActive(); check(checkMode || !committed)
                // Transport ceiling (the server's own 8 s for a check); controller applies its 20s post-activation bound.
                require(totalBytes + count * 2 <= if (checkMode) 256000 else MAX_COMMAND_BYTES)
                val bytes = ByteArray(count * 2)
                for (i in 0 until count) { bytes[i * 2] = samples[i].toByte(); bytes[i * 2 + 1] = (samples[i].toInt() shr 8).toByte() }
                totalBytes += bytes.size
                if (!ready) {
                    // A slow connection must not hold a growing microphone backlog.
                    if (pendingBytes + bytes.size > 160000) { bytes.fill(0); failLocked("pending_overflow"); return }
                    for (offset in bytes.indices step 6400) {
                        pending.addLast(bytes.copyOfRange(offset,minOf(bytes.size,offset+6400)))
                    }
                    pendingBytes += bytes.size; bytes.fill(0)
                } else {
                    try {
                        val target = checkNotNull(socket)
                        check(target.queueSize() + bytes.size <= 160000)
                        for (offset in bytes.indices step 6400) check(target.send(bytes.toByteString(offset,minOf(6400,bytes.size-offset))))
                    } finally { bytes.fill(0) }
                }
            } catch (error: Exception) { failLocked(sttFailureCause(error, "audio_limit")) }
        }
    }

    /** Called exactly at local endpoint; a provider segment cannot authorize this transition. */
    override fun commit() = synchronized(lock) {
        if (closed || failed) return@synchronized
        try {
            checkIdentity()
            if (checkMode) {
                // One commit at a time and only when ready: the server closes the session otherwise.
                check(ready && commitsSent == answered && commitsSent < 6); commitsSent++
                check(checkNotNull(socket).send("{\"type\":\"commit\"}")); return@synchronized
            }
            check(!committed); committed = true
            trace?.mark("stt_commit_requested")
            // Explicit manual commit supports short real utterances. Never wait or pad audio.
            if (totalBytes == 0L) { failLocked("empty_capture"); return@synchronized }
            if (ready) check(checkNotNull(socket).send("{\"type\":\"commit\"}"))
        } catch (error: Exception) { failLocked(sttFailureCause(error, "commit_failed")) }
    }

    /** True when the server accepted the session and takes checkpoints: only then may a command go past 20 s. */
    fun supportsLongSpeech(): Boolean = synchronized(lock) { ready && longSpeech && !failed && !closed && !committed }
    /** Asks how many words were heard so far, without committing anything. False when the server does not count them. */
    fun look(): Boolean = synchronized(lock) {
        if (!(ready && looks && !failed && !closed && !committed)) return@synchronized false
        try {
            checkIdentity()
            check(checkNotNull(socket).send("{\"type\":\"look\"}"))
            looksSent++; true
        } catch (error: Exception) { failLocked(sttFailureCause(error, "commit_failed")); false }
    }
    /** The capture ended where later speech was not for her: only this accepted text is the result, whatever the server finishes with. */
    fun keepOnly(text: String) = synchronized(lock) { keptText = text }
    /** Commits what was said so far and keeps listening. judge=true asks the server for the text so far (answered to onCheckpoint). */
    fun checkpoint(judge: Boolean): Boolean = synchronized(lock) {
        if (!(ready && longSpeech && !failed && !closed && !committed)) return@synchronized false
        try {
            checkIdentity()
            check(checkNotNull(socket).send("{\"type\":\"checkpoint\"}"))
            checkpointJudges.addLast(judge); true
        } catch (error: Exception) { failLocked(sttFailureCause(error, "commit_failed")); false }
    }

    /** null authorizes one batch attempt using the already captured WAV, never a second chat. */
    override fun failed(): Boolean = synchronized(lock) { failed }
    override fun ready(): Boolean = synchronized(lock) { ready }
    fun finalText(): String? = synchronized(lock) { if (failed || closed) null else finalText }
    fun awaitFinal(): String? {
        synchronized(lock) { keptText }?.let { return it }
        if (!completed.await(finalTimeoutMilliseconds, TimeUnit.MILLISECONDS)) fail("final_timeout")
        checkIdentity()
        return synchronized(lock) { if (!committed || failed || closed) null else finalText }
    }
    /** Why no final text authorized the command. Read after awaitFinal returned null. */
    fun missReason(): String = synchronized(lock) { failCause ?: if (committed) "closed" else "not_committed" }
    private fun failLocked(cause: String) {
        if(failed || closed || finalText!=null)return
        failed = true; failCause = cause; pending.forEach { it.fill(0) }; pending.clear(); pendingBytes = 0
        partialDisplay.clear();displayPartial("")
        socket?.cancel(); completed.countDown()
    }
    private fun fail(cause: String) = synchronized(lock) { if (!closed) failLocked(cause) }
    override fun close() = synchronized(lock) {
        if (closed) return@synchronized
        closed = true; pending.forEach { it.fill(0) }; pending.clear(); pendingBytes = 0
        partialDisplay.clear();displayPartial("")
        // A check ends with a normal close so the server logs it as completed, not as a fault.
        if (checkMode) socket?.close(1000, null) else socket?.cancel()
        completed.countDown()
    }
}

/** A transport ceiling for one command: two minutes plus a little; the controller applies the real limit. */
private const val MAX_COMMAND_BYTES = 4_000_000

/** Identity loss and cancellation are not protocol faults; anything else keeps the call site's token. */
internal fun sttFailureCause(error: Throwable, fallback: String): String = when (error) {
    is NodeNativeSession.IdentityUnavailable -> "identity_unavailable"
    is java.util.concurrent.CancellationException -> "cancelled"
    else -> fallback
}
