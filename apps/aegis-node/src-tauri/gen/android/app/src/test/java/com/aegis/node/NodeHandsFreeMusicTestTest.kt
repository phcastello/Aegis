package com.aegis.node

import okhttp3.OkHttpClient
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Random

class NodeHandsFreeMusicTestTest {
    /** The phone: audio mode, volume and listening are real state that the test must give back. */
    private class FakePhone(var playing: Boolean = true) : MusicTestHost {
        var mode = 0
        var volume = 12
        var route = "media=true;comm=-1"
        var listening = true            // normal hands-free is on before the test
        var acquires = 0
        var releases = 0
        var screenOn = false
        var openCaptures = 0
        var block: String? = null
        var busy = false
        val opened = mutableListOf<MusicWay>()
        var failRead: MusicWay? = null
        var onSleep: () -> Unit = {}
        /** What each way does to the phone while its capture is open. */
        var modeDisturbsVolume = true
        var current: MusicWay? = null
        var reads = 0
        var onRead: () -> Unit = {}
        var onState: () -> Unit = {}
        /** The effect is on only while the way that turns it on is open; a test can turn it off or silence the microphone. */
        var effectOn = false
        var silenced = false
        var enteredDuringCall = false

        // Same rule as the phone: any audio mode but normal is "in call" before a way starts.
        override fun readiness() = block ?: if (mode != 0) "in_call" else null
        override fun inCall() = musicCallRinging(mode)
        override fun state(): MusicAudioState { onState(); return MusicAudioState(mode, volume, 15, false, route, playing) }
        override fun reference() = MusicReference(false, 0, 0, null)
        override fun acquireListening(): Boolean {
            if (busy) return false
            acquires++; listening = false; return true
        }
        override fun releaseListening() { releases++; listening = true }
        override fun sleep(ms: Long) = onSleep()
        override fun keepScreenOn(on: Boolean) { screenOn = on }
        override fun open(way: MusicWay): MusicOpen {
            opened.add(way)
            if (way == MusicWay.COMMUNICATION_AEC) return MusicOpen.Unavailable("no_maker_aec")
            openCaptures++
            current = way
            effectOn = false; silenced = false
            if (way == MusicWay.COMMUNICATION_AEC_MODE && mode != 0) enteredDuringCall = true
            val before = Triple(mode, volume, route)
            if (way == MusicWay.COMMUNICATION_AEC_MODE) {
                mode = 3
                if (modeDisturbsVolume) volume = 9
                route = "media=true;comm=2"
                effectOn = true
            }
            // The same capture class as the phone, so the facts are what its probes say and not what the way is called.
            return MusicOpen.Ready(ProbedCapture(
                source = { buffer, count ->
                    reads++; onRead()
                    if (failRead == way) 0 else {
                        // Music alone at 1000, plus a loud tone while "calling" is not modelled: constant is enough.
                        for (i in 0 until count) buffer[i] = if (way == MusicWay.MIC) 2000 else 1000
                        count
                    }
                },
                routed = { 7 }, effectActive = { effectOn }, silenced = { silenced },
                lost = { if (way == MusicWay.COMMUNICATION_AEC_MODE && !effectOn) "effect_lost" else null },
                release = { openCaptures--; mode = before.first; volume = before.second; route = before.third; current = null }
            ))
        }
    }

    private class Scores(var wake: Boolean = true, var boom: Boolean = false, var aloneWakes: Boolean = false) : MusicScorer {
        val windows = mutableListOf<Int>()
        val leads = mutableListOf<Int>()
        var alone = 0
        var closed = 0
        override fun score(window: ShortArray, count: Int, from: Int): MusicCallScore {
            if (boom) error("scorer")
            if (from == 0) { alone++; return MusicCallScore(0.1f, null, aloneWakes) }
            windows.add(count); leads.add(from)
            return MusicCallScore(0.62f, 0.81f, wake)
        }
        override fun close() { closed++ }
    }

    private fun test(phone: FakePhone, scores: Scores = Scores(), seed: Long = 1) =
        HandsFreeMusicTest(phone, { scores }, Random(seed), 2, JSONObject().put("sdk", 33))

    @Test fun everyWayIsMeasuredOnceInAShuffledOrderWithTheAgreedCalls() {
        val orders = (1L..12L).map { seed ->
            val phone = FakePhone()
            val scores = Scores()
            val engine = test(phone, scores, seed)
            engine.run()
            assertEquals("finished", engine.status)
            assertEquals(MusicWay.values().toSet(), phone.opened.toSet())
            assertEquals(4, phone.opened.size)
            // 3 distances x 2 calls per way that opened (3 ways here; the maker canceller was missing)
            assertEquals(3 * 6, scores.windows.size)
            // Prompt then call: 5 s of walking at the first call of a distance, 2 s at the second.
            assertEquals(listOf(9, 6, 9, 6, 9, 6).map { it * 16000 }, scores.windows.take(6))
            assertEquals(listOf(5, 2, 5, 2, 5, 2).map { it * 16000 }, scores.leads.take(6))
            phone.opened.toList()
        }
        assertTrue("order must change with the seed", orders.toSet().size > 3)
    }

    @Test fun numbersComeFromTheAudioAndTheScorerAndAreLabelledByDistance() {
        val phone = FakePhone()
        val engine = test(phone)
        engine.run()
        val result = engine.result()
        val ways = result.getJSONArray("ways")
        val byId = (0 until ways.length()).associate { ways.getJSONObject(it).getString("way") to ways.getJSONObject(it) }
        // 2000 / 32768 is -24.3 dBFS; 1000 / 32768 is -30.3 dBFS
        assertEquals(-24.3, byId.getValue("mic").getDouble("musicAloneDb"), 0.05)
        assertEquals(-30.3, byId.getValue("voice_recognition").getDouble("musicAloneDb"), 0.05)
        assertEquals(-6.0, byId.getValue("voice_recognition").getDouble("musicVsMicDb"), 0.05)
        val calls = byId.getValue("mic").getJSONArray("calls")
        assertEquals(6, calls.length())
        assertEquals(listOf(1, 1, 2, 2, 3, 3), (0 until 6).map { calls.getJSONObject(it).getInt("distance") })
        assertEquals(0.62, calls.getJSONObject(0).getDouble("detectorPeak"), 0.0005)
        assertEquals(0.81, calls.getJSONObject(0).getDouble("verifierScore"), 0.0005)
        assertTrue(calls.getJSONObject(0).getBoolean("wouldWake"))
        assertEquals("no_maker_aec", byId.getValue("communication_aec").getString("unavailable"))
        assertEquals(1, result.getInt("schemaVersion"))
    }

    @Test fun theModeIsReportedAsTheOnlyWayThatChangesVolumeAndRoute() {
        val phone = FakePhone()
        val engine = test(phone)
        engine.run()
        val ways = engine.result().getJSONArray("ways")
        for (i in 0 until ways.length()) {
            val way = ways.getJSONObject(i)
            val changes = way.getJSONObject("changes")
            val shipped = way.getString("way") == "communication_aec_mode"
            if (way.isNull("unavailable")) {
                assertEquals(way.getString("way"), shipped, changes.getBoolean("volumeChanged"))
                assertEquals(shipped, changes.getBoolean("routeChanged"))
                assertEquals(shipped, changes.getBoolean("modeChanged"))
            }
            assertFalse(changes.optBoolean("playerStopped"))
        }
    }

    @Test fun everythingIsGivenBackAfterANormalEnd() {
        val phone = FakePhone()
        val scores = Scores()
        val engine = test(phone, scores)
        engine.run()
        assertGivenBack(phone, scores)
        val restored = engine.result().getJSONObject("restored")
        assertTrue(restored.getBoolean("mode") && restored.getBoolean("volume") && restored.getBoolean("route"))
        assertFalse(engine.result().getBoolean("restoreFailed"))
    }

    private fun assertGivenBack(phone: FakePhone, scores: Scores? = null) {
        assertTrue("listening restored", phone.listening)
        assertEquals("acquire and release pair up", phone.acquires, phone.releases)
        assertEquals("no capture left open", 0, phone.openCaptures)
        assertEquals(0, phone.mode)
        assertEquals(12, phone.volume)
        assertEquals("media=true;comm=-1", phone.route)
        assertFalse("screen flag cleared", phone.screenOn)
        if (scores != null) assertEquals(1, scores.closed)
    }

    @Test fun stoppingAtAnyMomentRestoresEverything() {
        // 4 ways x (2 + 4 + 6 x 6) seconds of 1280-sample reads, plus pauses and questions: cut at many points.
        val total = run { val p = FakePhone(); val e = test(p); e.run(); p.reads }
        assertTrue(total > 100)
        for (cut in listOf(1, 2, 5, 30, 90, 100, 150, 200, total / 3, total / 2, total - 5, total - 1)) {
            val phone = FakePhone()
            val scores = Scores()
            val engine = test(phone, scores)
            phone.onRead = { if (phone.reads == cut) engine.cancel("stopped") }
            engine.run()
            assertEquals("cut $cut", "stopped", engine.status)
            assertGivenBack(phone, scores)
        }
    }

    @Test fun stoppingWhileTheAudioModeIsOnStillGivesTheModeBack() {
        val phone = FakePhone()
        val engine = test(phone)
        phone.onRead = { if (phone.current == MusicWay.COMMUNICATION_AEC_MODE && phone.reads % 7 == 0) engine.cancel("left") }
        engine.run()
        assertEquals("stopped", engine.status)
        assertEquals("left", engine.progress().getString("reason"))
        assertGivenBack(phone)
    }

    @Test fun stoppingDuringThePauseOrTheQuestionWorksToo() {
        for (where in listOf("pause", "question")) {
            val phone = FakePhone()
            val engine = test(phone)
            phone.onSleep = { if (engine.progress().getJSONObject("step").getString("kind") == where) engine.cancel("stopped") }
            engine.run()
            assertEquals(where, "stopped", engine.status)
            assertGivenBack(phone)
        }
    }

    @Test fun aCrashInsideTheCaptureOrTheScorerIsReportedAndEverythingIsStillGivenBack() {
        val unreadable = FakePhone().also { it.failRead = MusicWay.MIC }
        val engine = test(unreadable)
        engine.run()
        // A way that cannot be read is recorded as unavailable; the test goes on with the others.
        assertEquals("finished", engine.status)
        assertGivenBack(unreadable)
        val ways = engine.result().getJSONArray("ways")
        assertTrue((0 until ways.length()).any { ways.getJSONObject(it).optString("unavailable") == "capture_failed" })

        val phone = FakePhone()
        val scores = Scores(boom = true)
        val broken = test(phone, scores)
        broken.run()
        assertEquals("failed", broken.status)
        assertEquals("unexpected", broken.progress().getString("reason"))
        assertGivenBack(phone, scores)
    }

    @Test fun releaseFailureIsReportedNotHidden() {
        val phone = object : MusicTestHost by FakePhone() {
            override fun releaseListening() = error("release")
        }
        val engine = HandsFreeMusicTest(phone, { Scores() }, Random(2))
        engine.run()
        assertTrue(engine.result().getBoolean("restoreFailed"))
    }

    @Test fun nothingStartsWithoutMusicPermissionOrAFreeAssistant() {
        val silent = FakePhone(playing = false)
        val a = test(silent); a.run()
        assertEquals("no_music", a.progress().getString("reason"))
        assertEquals(0, silent.acquires)
        assertTrue(silent.listening)
        val denied = FakePhone().also { it.block = "no_permission" }
        val b = test(denied); b.run()
        assertEquals("no_permission", b.progress().getString("reason"))
        assertEquals(0, denied.acquires)
        val busy = FakePhone().also { it.busy = true }
        val c = test(busy); c.run()
        assertEquals("busy", c.progress().getString("reason"))
        assertTrue(busy.listening && !busy.screenOn)
        val noModel = FakePhone()
        val d = HandsFreeMusicTest(noModel, { error("model_missing") }, Random(1)); d.run()
        assertEquals("no_model", d.progress().getString("reason"))
        assertEquals(0, noModel.acquires)
    }

    @Test fun theAnswerIsOnlyAcceptedWhileTheQuestionIsOpenAndTimesOutQuietly() {
        val phone = FakePhone()
        val engine = test(phone)
        assertFalse(engine.answer("same"))
        var answers = 0
        phone.onSleep = {
            if (engine.progress().getJSONObject("step").getString("kind") == "question") {
                assertFalse(engine.answer("loud"))
                if (answers++ == 0) assertTrue(engine.answer("much"))
            }
        }
        engine.run()
        val ways = engine.result().getJSONArray("ways")
        val given = (0 until ways.length()).map { ways.getJSONObject(it).getString("answer") }
        assertEquals(listOf("much", "none", "none", "none"), given)
    }

    private fun wayJson(engine: HandsFreeMusicTest, id: String): JSONObject {
        val ways = engine.result().getJSONArray("ways")
        return (0 until ways.length()).map { ways.getJSONObject(it) }.first { it.getString("way") == id }
    }

    @Test fun theEffectFactComesFromTheCaptureNotFromTheWay() {
        val engine = test(FakePhone())
        engine.run()
        assertTrue(wayJson(engine, "communication_aec_mode").getJSONObject("facts").getBoolean("effect"))
        assertFalse(wayJson(engine, "mic").getJSONObject("facts").getBoolean("effect"))
        // The effect turns off in the middle of the shipped way: its facts must say so, and the way is not measured.
        val phone = FakePhone()
        val lost = test(phone)
        phone.onRead = { if (phone.current == MusicWay.COMMUNICATION_AEC_MODE && phone.reads % 50 == 0) phone.effectOn = false }
        lost.run()
        val way = wayJson(lost, "communication_aec_mode")
        assertEquals("effect_lost", way.getString("unavailable"))
        assertFalse(way.getJSONObject("facts").getBoolean("effect"))
        assertEquals(0, way.getJSONArray("calls").length())
        assertEquals("finished", lost.status)
        assertGivenBack(phone)
    }

    @Test fun aMicrophoneSilencedMidWayMakesThatWayUnavailableNotAMissedCall() {
        val phone = FakePhone()
        val engine = test(phone)
        var seen = 0
        phone.onRead = { if (phone.current == MusicWay.VOICE_RECOGNITION && ++seen == 60) phone.silenced = true }
        engine.run()
        val way = wayJson(engine, "voice_recognition")
        assertEquals("silenced", way.getString("unavailable"))
        assertTrue(way.getJSONObject("facts").getBoolean("silenced"))
        assertEquals(0, way.getJSONArray("calls").length())
        assertEquals("finished", engine.status)
        assertGivenBack(phone)
    }

    @Test fun aCallBetweenTwoWaysEndsTheWholeTestAndTheModeIsNeverEnteredDuringIt() {
        // 1 is ringing; 3 is another app's call in communication mode, which only the readiness check can see.
        for ((seed, callMode) in (1L..12L).flatMap { listOf(it to 1, it to 3) }) {
            val phone = FakePhone()
            val engine = test(phone, Scores(), seed)
            var rang = false
            phone.onSleep = { if (!rang && engine.progress().getJSONObject("step").getString("kind") == "pause") { rang = true; phone.mode = callMode } }
            engine.run()
            assertEquals("seed $seed", "stopped", engine.status)
            assertEquals("in_call", engine.progress().getString("reason"))
            assertEquals("seed $seed: only the first way ran", 1, phone.opened.size)
            assertFalse("seed $seed", phone.enteredDuringCall)
            assertTrue(phone.listening && !phone.screenOn && phone.openCaptures == 0)
        }
    }

    @Test fun aCallThatArrivesWhileCapturingOrAskingEndsTheTestWithTheSameReason() {
        for (where in listOf("read", "question")) {
            val phone = FakePhone()
            val engine = test(phone)
            if (where == "read") phone.onRead = { if (phone.reads == 70) phone.mode = 2 }
            else phone.onSleep = { if (engine.progress().getJSONObject("step").getString("kind") == "question") phone.mode = 1 }
            engine.run()
            assertEquals(where, "stopped", engine.status)
            assertEquals(where, "in_call", engine.progress().getString("reason"))
            assertTrue(phone.listening && !phone.screenOn && phone.openCaptures == 0)
        }
    }

    @Test fun theMicrophonePolicyIsTheShippedOne() {
        assertFalse(musicMicrophoneBlocked(0, false, false))
        assertFalse(musicMicrophoneBlocked(0, false, true))
        assertTrue(musicMicrophoneBlocked(0, true, false))
        for (mode in listOf(1, 2)) { assertTrue(musicMicrophoneBlocked(mode, false, false)); assertTrue(musicMicrophoneBlocked(mode, false, true)) }
        // Communication mode is allowed only for the way's own capture, never when the mode is someone else's.
        assertTrue(musicMicrophoneBlocked(3, false, false))
        assertFalse(musicMicrophoneBlocked(3, false, true))
        assertTrue(musicCallRinging(1) && musicCallRinging(2) && !musicCallRinging(0) && !musicCallRinging(3))
    }

    @Test fun theFinalStatusComesOnlyAfterTheRestorationCheck() {
        val phone = FakePhone()
        val engine = test(phone)
        val seen = mutableListOf<String>()
        phone.onState = { seen.add(engine.status) }
        engine.run()
        assertEquals("finished", engine.status)
        assertTrue(seen.isNotEmpty())
        assertTrue("status while the phone is still being checked: ${seen.toSet()}", seen.all { it == "running" })
        assertNotNull(engine.result().optJSONObject("restored"))
    }

    @Test fun theMusicAloneIsScoredAsAControl() {
        val quiet = test(FakePhone(), Scores())
        quiet.run()
        assertFalse(wayJson(quiet, "mic").getBoolean("musicAloneWakes"))
        val scores = Scores(aloneWakes = true)
        val loud = test(FakePhone(), scores)
        loud.run()
        assertTrue(wayJson(loud, "mic").getBoolean("musicAloneWakes"))
        assertEquals(3, scores.alone)
    }

    @Test fun musicThatStopsAndComesBackInTheMiddleOfAWayIsRecorded() {
        val phone = FakePhone()
        val engine = test(phone)
        phone.onRead = {
            if (phone.reads == 40) phone.playing = false
            if (phone.reads == 80) phone.playing = true
        }
        engine.run()
        val first = engine.result().getJSONArray("ways").getJSONObject(0)
        assertTrue(first.getJSONObject("changes").getBoolean("playerStopped"))
        assertTrue(first.getJSONObject("after").getBoolean("playerActive"))
    }

    @Test fun theWholeTestFitsTheTenMinuteLease() {
        val phone = FakePhone()
        test(phone).run()
        val seconds = phone.reads * 1280 / 16000.0 + 3 * HandsFreeMusicTest.PAUSE_MS / 1000 + 4 * HandsFreeMusicTest.QUESTION_MS / 1000
        assertTrue("worst case $seconds s", seconds < 560)
    }

    @Test fun aDetectionInsideThePromptIsIgnoredAndOneAfterItIsVerified() {
        val verifier = Verifier(0.9f)
        val prompt = 5 * 16000
        val early = HandsFreeMusicScorer(Detector(3000, 0.97f), verifier).score(ShortArray(9 * 16000), 9 * 16000, prompt)
        assertFalse(early.wouldWake)
        assertNull(early.verifierScore)
        assertEquals(0, verifier.calls)
        // The prompt fired and then the call did too: the call is what counts.
        val both = HandsFreeMusicScorer(Detector(3000, 0.97f, later = prompt + 8000L), verifier).score(ShortArray(9 * 16000), 9 * 16000, prompt)
        assertTrue(both.wouldWake)
        assertEquals(1, verifier.calls)
        // The verifier still gets the audio before the call window, as in real listening.
        assertEquals(HandsFreeWakeVerifier.PRE_SAMPLES, verifier.candidate)
    }

    @Test fun theResultHoldsOnlyNumbersAndShortCodes() {
        val phone = FakePhone()
        val engine = test(phone)
        engine.run()
        val text = engine.result().toString()
        assertTrue("size ${text.length}", text.length < 8000)
        fun check(value: Any?) {
            when (value) {
                is JSONObject -> value.keys().forEach { check(value.get(it)) }
                is org.json.JSONArray -> for (i in 0 until value.length()) check(value.get(i))
                is String -> assertTrue("long text: $value", value.length <= 40)
            }
        }
        check(engine.result())
    }

    @Test fun levelsAreRmsInDecibelsAndSilenceHasAFloor() {
        assertEquals(-120.0, HandsFreeMusicTest.levels(ShortArray(100), 100).first, 0.0)
        val full = ShortArray(16000) { 32767 }
        assertEquals(0.0, HandsFreeMusicTest.levels(full, 16000).first, 0.01)
        // A short burst in silence: the mean is low, the loudest 100 ms block is not.
        val burst = ShortArray(16000).also { for (i in 0 until 1600) it[i] = 16384 }
        val (mean, peak) = HandsFreeMusicTest.levels(burst, 16000)
        assertTrue(peak > mean + 8)
        assertEquals(-6.0, peak, 0.1)
    }

    // The scorer: the real detector, then the real verifier around the first event.
    private class Detector(val eventAt: Long, val peak: Float, val later: Long = -1) : MusicDetectorPort {
        var resets = 0
        var seen = 0L
        override fun reset(): Boolean { resets++; seen = 0; return true }
        override fun process(samples: ShortArray, count: Int): Long {
            val start = seen
            seen += count
            return listOf(eventAt, later).firstOrNull { it in start until seen } ?: -1
        }
        override fun peak() = peak
    }

    private class Verifier(val value: Float, override val threshold: Float = 0.5f) : MusicVerifierPort {
        var calls = 0; var size = 0; var candidate = 0
        override fun score(samples: ShortArray, count: Int, candidate: Int): Float { calls++; size = count; this.candidate = candidate; return value }
    }

    @Test fun theVerifierSeesOnlyTheWindowAroundTheFirstEvent() {
        val verifier = Verifier(0.9f)
        val scorer = HandsFreeMusicScorer(Detector(60000, 0.97f), verifier)
        val score = scorer.score(ShortArray(64000), 64000, 0)
        assertEquals(0.97f, score.detectorPeak, 0f)
        assertEquals(0.9f, score.verifierScore!!, 0f)
        assertTrue(score.wouldWake)
        assertEquals(1, verifier.calls)
        assertEquals(HandsFreeWakeVerifier.MAX_INPUT_SAMPLES, verifier.size)
        assertEquals(HandsFreeWakeVerifier.PRE_SAMPLES, verifier.candidate)
        // An early event: no pre-roll to take, and the window ends where the audio ends.
        val early = Verifier(0.9f)
        HandsFreeMusicScorer(Detector(3000, 0.9f), early).score(ShortArray(4000), 4000, 0)
        assertEquals(4000, early.size)
        assertEquals(3000, early.candidate)
    }

    @Test fun noDetectorEventMeansNoVerifierAndNoWake() {
        val verifier = Verifier(0.99f)
        val score = HandsFreeMusicScorer(Detector(-1, 0.31f), verifier).score(ShortArray(20000), 20000, 0)
        assertEquals(0.31f, score.detectorPeak, 0f)
        assertNull(score.verifierScore)
        assertFalse(score.wouldWake)
        assertEquals(0, verifier.calls)
    }

    @Test fun aWeakVerifierScoreMeansItWouldNotHaveWoken() {
        val score = HandsFreeMusicScorer(Detector(8000, 0.9f), Verifier(0.2f)).score(ShortArray(20000), 20000, 0)
        assertNotNull(score.verifierScore)
        assertFalse(score.wouldWake)
        val noVerifier = HandsFreeMusicScorer(Detector(8000, 0.9f), null).score(ShortArray(20000), 20000, 0)
        assertTrue(noVerifier.wouldWake)
    }

    @Test fun theDetectorStartsEveryCallFromAResetAndNotFromThePreviousOne() {
        val detector = Detector(100, 0.5f)
        val scorer = HandsFreeMusicScorer(detector, null)
        scorer.score(ShortArray(2000), 2000, 0)
        scorer.score(ShortArray(2000), 2000, 0)
        assertEquals(2, detector.resets)
    }

    @Test fun theResultIsSentToTheOwnersServerWithTheNodeCredentialOnly() {
        MockWebServer().use { server ->
            server.enqueue(MockResponse().setResponseCode(204))
            server.enqueue(MockResponse().setResponseCode(500))
            val client = OkHttpClient()
            val origin = server.url("/").toString()
            val id = "11111111-2222-3333-4444-555555555555"
            assertEquals(204, MusicTestUpload.send(client, origin, "secret", id, """{"schemaVersion":1}"""))
            val request = server.takeRequest()
            assertEquals("PUT", request.method)
            assertEquals("/api/nodes/me/music-tests/$id", request.path)
            assertEquals("AegisNode secret", request.getHeader("Authorization"))
            assertEquals("""{"schemaVersion":1}""", request.body.readUtf8())
            assertEquals(500, MusicTestUpload.send(client, origin, "secret", id, "{}"))
        }
        assertEquals(-1, MusicTestUpload.send(OkHttpClient(), "http://127.0.0.1:1", "x", "id", "{}"))
    }
}
