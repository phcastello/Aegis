package com.aegis.node

import com.aegis.node.HandsFreeLongSpeech.Step
import com.aegis.node.HandsFreeLongSpeech.Verdict
import okhttp3.OkHttpClient
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger

/**
 * The end of a request held only by noise or by other people, through the real client of the stream (a scripted server over a real
 * socket) and through the piece-by-piece path of a capture over her voice. A fake clock is the sample count. All speech is invented.
 */
class NodeHandsFreeNoiseEndTest {
    private val client = OkHttpClient.Builder().retryOnConnectionFailure(false).build()
    private fun identity(server: MockWebServer) = NodeNativeSession.Session(server.url("/").toString().trimEnd('/'), "node", "test-secret")
    private fun s(seconds: Double) = (seconds * 16000).toInt()

    /** The server: tells what it can do, answers each look with the next count (null: nothing new came from the provider) and each checkpoint with the next cumulative text. */
    private class Script(val looksOn: Boolean = true, val looks: List<Int?> = emptyList(), val checkpoints: List<String> = emptyList())

    private inner class Rig(val script: Script, val judge: (tail: String, before: String) -> HandsFreeLongSpeech.Check) {
        val commands = CopyOnWriteArrayList<String>()
        val judged = CopyOnWriteArrayList<Pair<String, String>>()
        val lookReplies = AtomicInteger(); val checkAnswers = AtomicInteger()
        var asksLook = 0; var asksCheck = 0
        var lookProbe: (() -> Unit)? = null
        lateinit var attempt: HandsFreeRealtimeTranscription
        lateinit var speech: HandsFreeLongSpeech
        var position = 0
        fun start(server: MockWebServer) {
            val id = java.util.UUID.randomUUID().toString()
            var look = 0; var checkpoint = 0
            server.enqueue(MockResponse().withWebSocketUpgrade(object : WebSocketListener() {
                override fun onOpen(ws: WebSocket, response: Response) {
                    ws.send(JSONObject().put("type", "ready").put("transcriptionRequestId", id).put("minAudioMilliseconds", 0).put("longSpeech", true)
                        .apply { if (script.looksOn) put("looks", true) }.toString())
                }
                override fun onMessage(ws: WebSocket, text: String) {
                    commands.add(text)
                    when {
                        text.contains("look") -> ws.send(JSONObject().put("type", "look").put("transcriptionRequestId", id).put("look", look + 1).put("words", script.looks[look++] ?: JSONObject.NULL).toString())
                        text.contains("checkpoint") -> ws.send(JSONObject().put("type", "checkpoint").put("transcriptionRequestId", id).put("commit", checkpoint + 1).put("text", script.checkpoints[checkpoint++]).toString())
                        else -> ws.send(JSONObject().put("type", "final").put("transcriptionRequestId", id).put("text", "texto completo do servidor").toString())
                    }
                }
            }))
            attempt = HandsFreeRealtimeTranscription(client, identity(server), {}, requestId = id,
                onCheckpoint = { text -> Thread { speech.judged(text) { tail, before -> judged.add(tail to before); judge(tail, before) }; checkAnswers.incrementAndGet() }.start() },
                onLook = { fresh -> lookProbe?.invoke(); speech.words(fresh); lookReplies.incrementAndGet() })
            speech = HandsFreeLongSpeech({ _ -> attempt.checkpoint(true).also { if (it) asksCheck++ } }, { _ -> attempt.look().also { if (it) asksLook++ } })
            val begun = System.nanoTime()
            while (!attempt.ready() && System.nanoTime() - begun < 5_000_000_000L) Thread.sleep(5)
            assertTrue(attempt.ready())
            attempt.append(ShortArray(3200), 3200)
        }
        /** Speaks (a dip of 300 ms every 2 s) up to the second, waiting for each answer as the phone's thread would have it by then. */
        fun speakTo(seconds: Double): Step {
            var last = Step.GO_ON
            while (position < s(seconds) && last == Step.GO_ON) {
                position += 3200
                last = speech.step(position, if (position % 32000 < 4800) 4800 else 0, attempt.supportsLongSpeech())
                val limit = System.nanoTime() + 5_000_000_000L
                while ((lookReplies.get() < asksLook || checkAnswers.get() < asksCheck) && System.nanoTime() < limit) Thread.sleep(2)
            }
            return last
        }
    }

    private fun <T> rig(script: Script, judge: (String, String) -> HandsFreeLongSpeech.Check = { _, _ -> HandsFreeLongSpeech.Check(Verdict.FOR_HER, 1) }, body: (Rig) -> T): T =
        MockWebServer().use { server -> Rig(script, judge).also { it.start(server) }.let { r -> try { body(r) } finally { r.attempt.close() } } }

    @Test fun aShortReplyWithSteadyNoiseEndsAtTenSecondsBecauseNoNewWordCameBetweenTheTwoLooks() {
        rig(Script(looks = listOf(1, 1))) { r ->
            assertEquals(Step.GO_ON, r.speakTo(9.0))
            assertEquals(1, r.asksLook)
            assertEquals(Step.END, r.speakTo(11.0))
            assertTrue("ended at ${r.position}", r.position <= s(10.0) + 3200)
            assertEquals(2, r.asksLook); assertEquals(0, r.asksCheck)
            // Looks commit nothing: the only messages are the two looks.
            assertEquals(listOf("{\"type\":\"look\"}", "{\"type\":\"look\"}"), r.commands.toList())
        }
    }

    @Test fun aLookAnswerIsHandedOverAfterTheStreamLockIsReleasedSoTheCaptureThreadCannotDeadlockWithIt() {
        rig(Script(looks = listOf(1, 1))) { r ->
            var lockFree = false
            // The capture thread holds the long speech while it asks for a look (which needs the stream lock): a callback under that lock would wait for it.
            r.lookProbe = { val t = Thread { r.attempt.supportsLongSpeech() }; t.start(); t.join(3000); lockFree = !t.isAlive }
            r.speakTo(6.0)
            assertTrue(lockFree)
        }
    }

    @Test fun noWordsAtAllInBothLooksEndsToo() {
        rig(Script(looks = listOf(0, 0))) { r -> assertEquals(Step.END, r.speakTo(11.0)); assertTrue(r.position <= s(10.0) + 3200) }
    }

    @Test fun varyingNoiseThatBringsNewWordsAtTheSecondLookIsNotEndedByTheLooks() {
        rig(Script(looks = listOf(0, 3), checkpoints = listOf("um dois três"))) { r ->
            assertEquals(Step.GO_ON, r.speakTo(14.9))
            assertEquals(0, r.asksCheck)
            // The first check comes as before, at about 15 s.
            r.speakTo(16.5); assertEquals(1, r.asksCheck)
        }
    }

    private fun goesOnToTheFirstCheck(vararg looks: Int?) = rig(Script(looks = looks.toList(), checkpoints = listOf("quero saber o tempo"))) { r ->
        assertEquals(Step.GO_ON, r.speakTo(14.9))
        assertEquals(2, r.asksLook); assertEquals(0, r.asksCheck)
        r.speakTo(16.5); assertEquals(1, r.asksCheck); assertTrue(r.speech.forHer)
    }
    @Test fun withNoPartialAtAllNothingIsKnownAndHisSpeechGoesOnToTheFirstCheck() { goesOnToTheFirstCheck(null, null) }
    @Test fun partialsThatStopAfterTheFirstLookDoNotEndHisSpeech() { goesOnToTheFirstCheck(3, null) }
    @Test fun aFirstLookWithoutDataLeavesNothingToCompareAndDoesNotEndHisSpeech() { goesOnToTheFirstCheck(null, 0) }

    @Test fun anOldServerWithoutLooksIsNeverAskedAndTheCaptureStaysAsToday() {
        rig(Script(looksOn = false, checkpoints = listOf("não"))) { r ->
            assertEquals(Step.GO_ON, r.speakTo(14.9))
            assertEquals(0, r.asksLook); assertTrue(r.commands.isEmpty())
            r.speakTo(16.5); assertEquals(1, r.asksCheck)
        }
    }

    @Test fun anotherPersonsTalkAfterHisAcceptedWordsIsJudgedApartAndCutOffAndNeverSent() {
        val calls = AtomicInteger()
        // The judge sees the later part only, with what he said as context, and says clearly it is not for her.
        val judge: (String, String) -> HandsFreeLongSpeech.Check = { tail, before ->
            if (calls.getAndIncrement() == 0) HandsFreeLongSpeech.Check(Verdict.FOR_HER, 1)
            else HandsFreeLongSpeech.Check(Verdict.NOT_FOR_HER, HandsFreeLongSpeech.wordsOf(tail), before.isNotBlank())
        }
        rig(Script(looks = listOf(1, 3), checkpoints = listOf("não", "não ele disse que chega amanhã e ela respondeu")), judge) { r ->
            assertEquals(Step.GO_ON, r.speakTo(16.5))
            assertTrue(r.speech.forHer); assertEquals("não", r.speech.acceptedText)
            assertEquals(Step.END, r.speakTo(40.0))
            assertEquals(listOf("não" to "", "ele disse que chega amanhã e ela respondeu" to "não"), r.judged.toList())
            assertNotNull(r.speech.cutAt); assertTrue(r.speech.cutAt!! < s(17.0))
            // Only the accepted text is the result, whatever the server finishes with.
            // The same step the controller runs at the end of a command: text and audio are cut together.
            assertEquals(r.speech.cutAt, handsFreeKeepAccepted(commandOf(r.position), r.speech, r.attempt)); r.attempt.commit()
            assertEquals("não", r.attempt.awaitFinal())
        }
    }
    private fun commandOf(samples: Int) = HandsFreeCommandCapture(ShortArray(320000), 0, HandsFreeSpeechClassifier { true }).apply {
        extendLimit(samples + 3200)
        while (length < samples) append(ShortArray(3200) { if (it % 2 == 0) 2000 else -2000 }, 3200)
    }

    @Test fun withoutACutTheWholeCommandAndTheServersTextAreSent() {
        rig(Script(looks = listOf(1, 1))) { r ->
            assertEquals(Step.END, r.speakTo(11.0))
            assertEquals(r.position, handsFreeKeepAccepted(commandOf(r.position), r.speech, r.attempt)); r.attempt.commit()
            assertEquals("texto completo do servidor", r.attempt.awaitFinal())
        }
    }

    @Test fun ifTheJudgeDoesNotAnswerAfterAnAcceptedPartHisSpeechIsNotCut() {
        val calls = AtomicInteger()
        rig(Script(looks = listOf(1, 3), checkpoints = listOf("quero saber o tempo", "quero saber o tempo de amanhã e de depois")),
            { tail, _ -> if (calls.getAndIncrement() == 0) HandsFreeLongSpeech.Check(Verdict.FOR_HER, 4) else HandsFreeLongSpeech.Check(Verdict.UNKNOWN, HandsFreeLongSpeech.wordsOf(tail)) }) { r ->
            r.speakTo(16.5)
            assertEquals(Step.GO_ON, r.speakTo(37.0))
            assertEquals(2, r.judged.size); assertNull(r.speech.cutAt); assertEquals("quero saber o tempo", r.speech.acceptedText)
        }
    }

    @Test fun anOldDirectionAnswerWithoutContextNeverCutsEvenWhenItSaysNotForHer() {
        val g = HandsFreeLongSpeech({ true })
        g.step(s(16.0), 4800, true); g.judged("um dois") { _, _ -> HandsFreeLongSpeech.Check(Verdict.FOR_HER, 2) }
        g.step(s(36.5), 4800, true)
        g.judged("um dois três quatro") { tail, _ -> assertEquals("três quatro", tail); HandsFreeLongSpeech.Check(Verdict.NOT_FOR_HER, 2, withContext = false) }
        assertNull(g.cutAt); assertEquals(Step.GO_ON, g.step(s(37.0), 0, true))
    }

    @Test fun aLongStoryWithShortPausesGoesToTwoMinutesWithWholeWordsAndNoCut() {
        var texts = ""; var checks = 0; var lookDue = 0; var checkDue = false
        val g = HandsFreeLongSpeech({ checkDue = true; true }, { lookDue++; true })
        var position = 0; var last = Step.GO_ON
        while (last == Step.GO_ON && position < s(130.0)) {
            position += 3200
            last = g.step(position, if (position % 32000 < 4800) 4800 else 0, true)
            // Every look and check is answered at once and brings new words (a pause under 0.8 s never ends it).
            while (lookDue > 0) { lookDue--; g.words(8) }
            if (checkDue) { checkDue = false; checks++; texts = (texts + " palavra$checks inteira").trim(); g.judged(texts) { _, _ -> HandsFreeLongSpeech.Check(Verdict.FOR_HER, 2) } }
        }
        assertEquals(Step.END, last); assertTrue("ended at $position", position >= s(119.0))
        assertEquals(6, checks); assertNull(g.cutAt); assertEquals(texts, g.acceptedText)
    }

    // The same rules for a capture over her voice, which transcribes pieces apart. Each piece remembers its window.
    private inner class Pieces(val said: (from: Int, to: Int) -> String?, run: (() -> Unit) -> Unit = { it() },
                               val judgeWith: (String, String) -> HandsFreeLongSpeech.Check = { _, _ -> HandsFreeLongSpeech.Check(Verdict.FOR_HER, 1) }) {
        var length = 0; private val asked = java.util.IdentityHashMap<ByteArray, Pair<Int, Int>>()
        val windows = mutableListOf<Pair<Int, Int>>()
        val judged = mutableListOf<Pair<String, String>>()
        val speech = HandsFreeLongSpeech.overPieces(object : HandsFreeLongSpeechHost {
            override fun transcribe(wav: ByteArray): String? { val w = asked.getValue(wav); windows.add(w); return said(w.first, w.second) }
            override fun judge(tail: String, before: String): HandsFreeLongSpeech.Check { judged.add(tail to before); return judgeWith(tail, before) }
            override fun warn() {}
        }, { start -> handsFreeWav(ShortArray(s(130.0)), length - start, start).also { asked[it] = start to length } }, run)
        fun speakTo(seconds: Double): Pair<Step, Int> {
            var last = Step.GO_ON
            while (length < s(seconds) && last == Step.GO_ON) {
                length += 3200
                last = speech.step(length, if (length % 32000 < 4800) 4800 else 0, true)
            }
            return last to length
        }
    }

    @Test fun overHerVoiceAShortReplyWithNoiseEndsAtTenSecondsAndEachLookPaysOnlyForItsOwnPiece() {
        val p = Pieces({ from, _ -> if (from == 0) "não" else "" })
        val (step, position) = p.speakTo(12.0)
        assertEquals(Step.END, step); assertTrue(position <= s(10.0) + 3200)
        // Two pieces of about 5 s each, never the whole audio again.
        assertEquals(2, p.windows.size)
        assertTrue(p.windows.all { (a, b) -> b - a <= s(5.0) + 3200 })
        assertTrue(p.judged.isEmpty())
    }

    @Test fun overHerVoiceAFailedTranscriptionOfALookIsNoAnswerAndDoesNotEndHisSpeech() {
        val p = Pieces({ from, _ -> if (from == 0) null else "" })
        assertEquals(Step.GO_ON, p.speakTo(12.0).first)
    }

    @Test fun overHerVoiceASlowFirstLookIsAnsweredBeforeTheSecondIsAskedSoItsAnswerIsNeverTakenForTheSecond() {
        val waiting = ArrayDeque<() -> Unit>()
        val p = Pieces({ from, _ -> if (from == 0) "" else "quero saber o tempo" }, run = { waiting.addLast(it) })
        // The answers come back in the opposite order of the questions whenever two are waiting.
        fun answer() { while (waiting.isNotEmpty()) waiting.removeLast()() }
        p.speakTo(12.0); answer()
        p.speakTo(13.0); answer()
        assertEquals(Step.GO_ON, p.speakTo(14.9).first)
        assertEquals(listOf(0, s(5.0)), p.windows.map { it.first })
    }

    @Test fun overHerVoiceAFailedTranscriptionOfAFirstCheckGoesOnToTheNextOne() {
        val p = Pieces({ from, to -> if (from == 0 && to in s(15.0)..s(18.0)) null else "palavra${from}a$to" })
        assertEquals(Step.GO_ON, p.speakTo(25.0).first)
        assertTrue(p.judged.isEmpty())
        assertEquals(Step.GO_ON, p.speakTo(30.5).first)
        assertEquals(1, p.judged.size); assertTrue(p.speech.forHer)
    }

    @Test fun overHerVoiceAFailedTranscriptionOfALaterCheckDoesNotCutAndTheNextOneCoversItsPart() {
        val p = Pieces({ from, to -> if (from > s(14.0) && to < s(40.0)) null else "palavra${from}a$to" })
        assertEquals(Step.GO_ON, p.speakTo(54.0).first)
        assertEquals(1, p.judged.size); assertNull(p.speech.cutAt)
        val accepted = p.speech.acceptedAt
        assertEquals(Step.GO_ON, p.speakTo(60.0).first)
        assertEquals(2, p.judged.size); assertEquals(accepted, p.windows.last().first)
    }

    @Test fun overHerVoiceWordsAtBothLooksGoOnToTheFirstCheckWhichJudgesTheWholeAudio() {
        val p = Pieces({ from, to -> "palavra${from}a$to" })
        p.speakTo(16.5)
        assertEquals(1, p.judged.size); assertEquals("", p.judged[0].second)
        assertEquals(0, p.windows.last().first)
    }

    @Test fun overHerVoiceOtherPeoplesTalkAfterTheAcceptedPartIsCutWhereTheAcceptedPartEnded() {
        var asked = 0
        val p = Pieces({ from, _ -> if (from == 0) "bom dia" else "então ela falou que" }) { tail, before ->
            if (asked++ == 0) HandsFreeLongSpeech.Check(Verdict.FOR_HER, 2) else HandsFreeLongSpeech.Check(Verdict.NOT_FOR_HER, HandsFreeLongSpeech.wordsOf(tail), before.isNotBlank())
        }
        val (step, position) = p.speakTo(45.0)
        assertEquals("${p.judged} ${p.windows} at $position", Step.END, step)
        assertEquals(listOf("bom dia" to "", "então ela falou que" to "bom dia"), p.judged.toList())
        assertNotNull(p.speech.cutAt); assertTrue(p.speech.cutAt!! <= position)
        assertEquals("bom dia", p.speech.acceptedText)
    }
}
