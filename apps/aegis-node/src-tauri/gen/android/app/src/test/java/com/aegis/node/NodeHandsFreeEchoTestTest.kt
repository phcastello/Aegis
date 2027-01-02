package com.aegis.node

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class NodeHandsFreeEchoTestTest {
    private class Phone : EchoHost {
        var releases = 0
        var screenOn = false
        var busy = false
        var speaker: Boolean? = true
        var voice: EchoReading? = sampleReading()
        val opened = mutableListOf<MusicWay>()
        val events = mutableListOf<String>()
        var read = 0L
        var onRead: (Long) -> Unit = {}
        override fun readiness(): String? = null
        override fun inCall() = false
        override fun state() = MusicAudioState(0, 12, 15, false, "media=true", false)
        override fun reference() = MusicReference(false, 0, 0, null)
        override fun acquireListening() = !busy
        override fun releaseListening() { releases++ }
        override fun sleep(ms: Long) {}
        override fun keepScreenOn(on: Boolean) { screenOn = on }
        override fun open(way: MusicWay): MusicOpen {
            opened.add(way)
            return MusicOpen.Ready(ProbedCapture(
                // The microphone hears the sample index, so a test can tell which instant each stored sample is.
                source = { buffer, count -> for (i in 0 until count) buffer[i] = ((read + i) % 30000).toShort(); read += count; onRead(read); count },
                routed = { 7 }, effectActive = { true }, silenced = { false }, release = {}))
        }
        override fun speakerOutput() = speaker
        var readingHook: (() -> EchoReading?)? = null
        var onAbort: () -> Unit = {}
        override fun reading() = readingHook?.invoke() ?: if (readingHook != null) null else voice
        override fun abortReading() = onAbort()
        override fun play(pcm: ShortArray) { events.add("play@$read:${pcm.size}") }
        override fun stopPlaying() { events.add("stop") }
    }

    companion object {
        /** Her voice as a ramp that is never zero, long enough for every stage. */
        internal fun sampleReading() = EchoReading(ShortArray(60 * 16000) { (it % 7000 + 1).toShort() }, ShortArray(36 * 16000) { (it % 5000 + 1).toShort() }, ShortArray(20 * 16000) { (it % 3000 + 1).toShort() })
    }

    private fun engine(phone: Phone, saved: MutableList<EchoClip>, way: EchoWay = EchoWay.SPEAKER_OWN, start: Int = 0, on: Boolean = true,
        stages: MutableList<Int> = mutableListOf(), full: Boolean = false) =
        HandsFreeEchoTest(phone, "s", way, start, { on }, { if (full) false else { saved.add(it); true } }) { stages.add(it) }

    @Test fun aWayRecordsAloneThenTwelveLinesThenWaitsForTheTvAndNothingStartsBeforeTheOwnerContinues() {
        val phone = Phone(); val saved = mutableListOf<EchoClip>(); val stages = mutableListOf<Int>()
        val first = engine(phone, saved, stages = stages).also { it.run() }
        assertEquals("waiting", first.status); assertEquals("tv", first.reason)
        assertEquals(listOf(1, 2), stages)
        assertEquals(1 + 12, saved.size)
        assertEquals(listOf("alone") + List(12) { "phrase" }, saved.map { it.part })
        assertEquals(1, phone.releases); assertFalse(phone.screenOn)
        // Continuing is a new run that starts at the TV, after the three seconds to get ready.
        val second = engine(phone, saved, start = 2, stages = stages).also { it.run() }
        assertEquals("finished", second.status); assertNull(second.reason)
        assertEquals(listOf("tv"), saved.drop(13).map { it.part })
        assertEquals(2, phone.releases)
    }

    @Test fun eachClipKeepsWhatWasHeardAndWhatWasPlayedAtTheSameInstantWithItsPhraseAndMoment() {
        val phone = Phone(); val saved = mutableListOf<EchoClip>()
        engine(phone, saved, start = 1).also { it.run() }
        // Only the phrases ran: a way is never skipped to the TV without the owner.
        assertEquals(12, saved.size)
        val slot = HandsFreeEchoTest.SLOT_MS * 16
        assertTrue(saved.all { it.pcm.size == slot && it.reference.size == slot && it.momentMs == HandsFreeEchoTest.LEAD_MS && it.way == "speaker_own" })
        assertEquals(HandsFreeEchoTest.PHRASES, saved.map { it.phrase })
        assertEquals(12, saved.map { it.id }.toSet().size)
        val voice = phone.voice!!.phrases
        saved.forEachIndexed { i, clip ->
            // The reference of slot i is the same stretch of her voice as the microphone's stretch of time.
            assertArrayEquals(voice.copyOfRange(i * slot, (i + 1) * slot), clip.reference)
            assertEquals(((3 * 16000L + i * slot) % 30000).toShort(), clip.pcm[0]) // after the 3 s to get ready
        }
        assertTrue(phone.events.first().startsWith("play@${3 * 16000}:"))
        assertEquals("stop", phone.events.last())
    }

    @Test fun theAloneStretchIsSixtySecondsAndTheTvStretchTwenty() {
        val phone = Phone(); val saved = mutableListOf<EchoClip>()
        engine(phone, saved, start = 0).also { it.run() }
        assertEquals(60 * 16000, saved[0].pcm.size); assertArrayEquals(phone.voice!!.alone, saved[0].reference)
        assertNull(saved[0].phrase); assertNull(saved[0].momentMs)
        val tv = mutableListOf<EchoClip>()
        engine(Phone(), tv, start = 2).also { it.run() }
        assertEquals(1, tv.size); assertEquals(20 * 16000, tv[0].pcm.size); assertEquals("tv", tv[0].part)
    }

    @Test fun eachWayOpensItsOwnMicrophoneAndChecksWhereHerVoiceWillComeOut() {
        for ((way, mic) in listOf(EchoWay.SPEAKER_BUILTIN to MusicWay.COMMUNICATION_AEC_MODE, EchoWay.SPEAKER_OWN to MusicWay.MIC, EchoWay.HEADPHONES to MusicWay.MIC)) {
            val phone = Phone().apply { speaker = way.speaker }
            engine(phone, mutableListOf(), way = way, start = 2).also { it.run() }
            assertEquals(way.id, listOf(mic), phone.opened)
        }
        for ((way, output, why) in listOf(Triple(EchoWay.SPEAKER_OWN, false, "need_speaker"), Triple(EchoWay.SPEAKER_BUILTIN, false, "need_speaker"), Triple(EchoWay.HEADPHONES, true, "need_headphones"))) {
            val phone = Phone().apply { speaker = output }
            val e = engine(phone, mutableListOf(), way = way).also { it.run() }
            assertEquals(why, e.reason); assertEquals("failed", e.status); assertTrue(phone.opened.isEmpty()); assertTrue(phone.events.none { it.startsWith("play") })
            assertFalse(phone.screenOn)
        }
        // An Android that cannot tell goes on.
        assertEquals("waiting", engine(Phone().apply { speaker = null }, mutableListOf(), way = EchoWay.HEADPHONES).also { it.run() }.status)
    }

    @Test fun pausingStopsHerVoiceKeepsWhatIsDoneAndReleasesTheListening() {
        val phone = Phone(); val saved = mutableListOf<EchoClip>(); val stages = mutableListOf<Int>()
        lateinit var e: HandsFreeEchoTest
        e = engine(phone, saved, stages = stages)
        phone.onRead = { if (it > 3 * 16000 + 60 * 16000 + 3 * 16000 + 5 * 16000 * 3) e.cancel("paused") } // during the fifth line
        e.run()
        assertEquals("stopped", e.status); assertEquals("paused", e.reason)
        assertEquals(listOf(1), stages) // only the alone stretch is done; the phrases start again
        assertTrue(saved.size in 5..6 && saved[0].part == "alone")
        assertEquals("stop", phone.events.last()); assertEquals(1, phone.releases); assertFalse(phone.screenOn)
    }

    @Test fun cancellingWhileHerVoiceIsBeingFetchedEndsTheTestAtOnceAndGivesTheListeningBack() {
        val phone = Phone(); val fetching = CountDownLatch(1); val gate = CountDownLatch(1); val saved = mutableListOf<EchoClip>()
        phone.readingHook = { fetching.countDown(); gate.await(5, TimeUnit.SECONDS); null } // a slow server: without the abort this waits the full 5 s
        phone.onAbort = { gate.countDown() }
        val e = engine(phone, saved)
        val thread = Thread(e::run).apply { start() }
        assertTrue(fetching.await(2, TimeUnit.SECONDS))
        val from = System.nanoTime(); e.cancel("paused"); thread.join(2000)
        assertFalse(thread.isAlive); assertTrue(System.nanoTime() - from < 2_000_000_000L)
        assertEquals("stopped", e.status); assertEquals("paused", e.reason)
        assertEquals(1, phone.releases); assertFalse(phone.screenOn); assertTrue(phone.opened.isEmpty() && saved.isEmpty())
    }

    @Test fun aWayStartedAgainGetsANewSessionSoItsClipIdsAreNewAndAContinuationKeepsThem() {
        val first = NodeEchoTest.sessionFor(true, null); val again = NodeEchoTest.sessionFor(true, first)
        assertNotEquals(first, again)
        assertNotEquals(HandsFreeEchoTest.clipId(first, "speaker_own", "alone", 0), HandsFreeEchoTest.clipId(again, "speaker_own", "alone", 0))
        assertEquals(again, NodeEchoTest.sessionFor(false, again)) // continuing a paused way keeps the session
    }

    @Test fun theUploadIsNeverCalledSentWhileAClipWaitsOrWasRefused() {
        assertEquals("sent", NodeEchoTest.sendStatus("sent", 0, 0))
        assertEquals("waiting", NodeEchoTest.sendStatus("sent", 3, 0)) // one clip went, others have not
        assertEquals("rejected", NodeEchoTest.sendStatus("sent", 0, 1)) // a later 204 does not hide the gateway's 413
        assertEquals("rejected", NodeEchoTest.sendStatus("waiting", 2, 1))
        assertEquals("server_full", NodeEchoTest.sendStatus("server_full", 2, 0))
    }

    @Test fun nothingIsRecordedWithoutTheCollectionTheServerVoiceOrTheMicrophoneAndTheListeningIsAlwaysGivenBack() {
        var phone = Phone(); var e = engine(phone, mutableListOf(), on = false).also { it.run() }
        assertEquals("no_collection", e.reason); assertTrue(phone.opened.isEmpty())
        phone = Phone().apply { voice = null }; e = engine(phone, mutableListOf()).also { it.run() }
        assertEquals("reading_unavailable", e.reason); assertEquals(1, phone.releases); assertTrue(phone.opened.isEmpty())
        phone = Phone().apply { busy = true }; e = engine(phone, mutableListOf()).also { it.run() }
        assertEquals("busy", e.reason); assertEquals(0, phone.releases)
        val full = mutableListOf<EchoClip>(); phone = Phone(); e = engine(phone, full, full = true).also { it.run() }
        assertEquals("storage_full", e.reason); assertTrue(full.isEmpty()); assertEquals(1, phone.releases)
    }

    @Test fun theScreenSeesTheLineWithItsPlaceAndTheNextOneAndNeverAudio() {
        val phone = Phone(); val seen = mutableListOf<String>()
        lateinit var e: HandsFreeEchoTest
        e = engine(phone, mutableListOf(), start = 1)
        phone.onRead = { val s = e.progress().getJSONObject("step"); if (s.getString("kind") == "line") seen.add("${s.getInt("index")}:${s.getString("phrase")}>${s.opt("next")}") }
        e.run()
        assertEquals("1:aham>nossa_que_legal", seen.first()); assertEquals("12:para>null", seen.last())
        assertEquals(12, seen.map { it.substringBefore('>') }.toSet().size)
        val last = e.progress()
        assertEquals("waiting", last.getString("status")); assertEquals(2, last.getJSONObject("echo").getInt("stage"))
    }

    @Test fun herVoiceFromTheServerIsBroughtTo16kHzWithoutChangingItsLength() {
        val ramp = ShortArray(24000) { it.toShort() }
        val out = echoResample(ramp)
        assertEquals(16000, out.size)
        assertEquals(0, out[0].toInt()); assertEquals(150, out[100].toInt()); assertEquals(23998, out[15999].toInt().coerceAtMost(23998))
        assertEquals(0, echoResample(ShortArray(0)).size)
    }

    @Test fun anEchoClipIsUploadedWithItsReferenceAndLabelsAndTheTwoScreensNeverTouchEachOthersClips() {
        val clip = WakeDatasetClip("e", 0L, ShortArray(4) { 1 }, org.json.JSONObject().put("origin", "echo_test").put("groupId", "g")
            .put("echoWay", "headphones").put("echoPart", "phrase").put("phrase", "para").put("momentMs", 500), "id", ShortArray(4) { 2 })
        val body = clip.payload()
        assertEquals("echo_test", body.getString("origin")); assertEquals("headphones", body.getString("echoWay"))
        assertEquals("para", body.getString("phrase")); assertEquals(500, body.getInt("momentMs"))
        val wav = java.util.Base64.getDecoder().decode(body.getString("wav")); val reference = java.util.Base64.getDecoder().decode(body.getString("referenceWav"))
        assertEquals(wav.size, reference.size)
        assertEquals(java.security.MessageDigest.getInstance("SHA-256").digest(reference).joinToString("") { "%02x".format(it) }, body.getString("referenceSha256"))
        assertFalse(body.has("postWav"))

        val dir = java.nio.file.Files.createTempDirectory("echo-kept").toFile()
        try {
            fun info(id: String, echo: Boolean) = KeptCall(id, "speaker_own", "alone", true, 1L, -30.0, "", echo)
            writeKept(dir, info("echo-1", true), "{}".toByteArray()); writeKept(dir, info("call-1", false), "{}".toByteArray())
            assertEquals(listOf("echo-1"), keptCalls(dir).filter { it.echo }.map { it.id })
            assertEquals(listOf("call-1"), keptCalls(dir).filter { !it.echo }.map { it.id })
            removeKept(dir, null, except = setOf("echo-1"))
            assertEquals(listOf("echo-1"), keptCalls(dir).map { it.id })
            writeKept(dir, info("call-2", false), "{}".toByteArray())
            assertEquals(listOf("call-2"), promoteKept(dir, except = setOf("echo-1")))
            assertEquals(listOf("echo-1"), promoteKept(dir, only = setOf("echo-1")))
        } finally { dir.deleteRecursively() }
    }
}
