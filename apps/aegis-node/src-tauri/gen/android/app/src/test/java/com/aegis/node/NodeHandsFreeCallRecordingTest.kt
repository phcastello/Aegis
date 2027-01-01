package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Base64

class NodeHandsFreeCallRecordingTest {
    private class Phone : MusicTestHost {
        var releases = 0
        var screenOn = false
        var busy = false
        val events = mutableListOf<String>()
        val opened = mutableListOf<MusicWay>()
        var onRead: () -> Unit = {}
        var feed: (ShortArray, Int) -> Int = { buffer, count -> onRead(); events.add("read"); for (i in 0 until count) buffer[i] = 1000; count }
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
                source = { buffer, count -> feed(buffer, count) },
                routed = { 7 }, effectActive = { true }, silenced = { false }, release = {}))
        }
    }

    private val plan = CallPlan("shower", "woman", true, 3)
    private fun engine(phone: Phone, saved: MutableList<CallClip>, startAt: Int = 0, on: Boolean = true, full: Boolean = false,
        done: MutableList<Int> = mutableListOf(), target: Int = 3) =
        HandsFreeCallRecording(phone, "s", CallPlan("shower", "woman", true, target), startAt, { on }, { phone.events.add("vibrate") },
            { if (full) false else { saved.add(it); true } }) { done.add(it) }

    @Test fun eachCallIsAskedByVibrationThenAStillMomentThenTheWindowAndTheLabelsComeFromTheChoice() {
        val phone = Phone(); val saved = mutableListOf<CallClip>()
        val engine = engine(phone, saved).also { it.run() }
        assertEquals("finished", engine.status)
        assertEquals(3, saved.size)
        assertEquals(setOf(MusicWay.MIC), phone.opened.toSet()) // the wake word listening's own microphone
        assertTrue(saved.all { it.situation == "shower" && it.speaker == "woman" && it.withCall && it.pcm.size == HandsFreeCallRecording.WINDOW_SECONDS * HandsFreeCallRecording.RATE })
        assertEquals(3, saved.map { it.id }.toSet().size)
        // Between the vibration and the first kept read there is the waiting time, which is read and thrown away.
        val at = phone.events.indexOf("vibrate")
        val waitReads = (HandsFreeCallRecording.WAIT_MS * HandsFreeCallRecording.RATE / 1000 + 1279) / 1280
        assertTrue(phone.events.subList(at + 1, at + 1 + waitReads).all { it == "read" })
        assertEquals(3, phone.events.count { it == "vibrate" })
        assertEquals(1, phone.releases); assertFalse(phone.screenOn)
    }

    @Test fun pausingKeepsTheCountAndContinuingRepeatsNoCall() {
        val phone = Phone(); val first = mutableListOf<CallClip>(); val counts = mutableListOf<Int>()
        lateinit var one: HandsFreeCallRecording
        one = engine(phone, first, done = counts)
        var reads = 0
        phone.onRead = { if (++reads == 200) one.cancel("paused") }
        one.run()
        assertEquals("stopped", one.status); assertEquals("paused", one.reason); assertEquals(1, phone.releases)
        assertEquals(1, counts.last()) // one call finished before the pause
        val second = mutableListOf<CallClip>()
        phone.onRead = {}
        engine(phone, second, startAt = counts.last()).also { it.run(); assertEquals("finished", it.status) }
        assertEquals(3, (first + second).map { it.id }.toSet().size)
    }

    @Test fun withoutCollectionOrRoomTheListeningComesBackAndNothingIsKept() {
        val saved = mutableListOf<CallClip>()
        assertEquals("no_collection", engine(Phone(), saved, on = false).also { it.run() }.reason)
        val phone = Phone().apply { busy = true }
        assertEquals("busy", engine(phone, saved).also { it.run() }.reason)
        val pendingPhone = Phone()
        val stopped = engine(pendingPhone, saved, full = true).also { it.run() }
        assertEquals("storage_full", stopped.reason); assertEquals(1, pendingPhone.releases)
        assertTrue(saved.isEmpty())
    }

    @Test fun theWholeWindowIsKeptUncutAndStartsOnlyAfterThePulseAndAboutASecondBeforeTheAgoraCue() {
        val phone = Phone(); val saved = mutableListOf<CallClip>()
        var at = 0
        lateinit var engine: HandsFreeCallRecording
        engine = engine(phone, saved, target = 1)
        val kinds = mutableListOf<Pair<String, Int>>() // step at each read, with the samples heard so far
        phone.onRead = { kinds.add(engine.progress().getJSONObject("step").getString("kind") to at) }
        val rate = HandsFreeCallRecording.RATE
        // Every sample carries its own position, so the clip shows exactly which part of the stream it holds.
        phone.feed = { buffer, count -> phone.onRead(); phone.events.add("read"); for (i in 0 until count) buffer[i] = ((at + i) % 32000).toShort(); at += count; count }
        engine.run()
        val clip = saved.single()
        val windowStart = (HandsFreeCallRecording.READY_SECONDS + HandsFreeCallRecording.REST_SECONDS) * rate + HandsFreeCallRecording.WAIT_MS * rate / 1000
        assertEquals(4.0, clip.pcm.size / rate.toDouble(), 0.0001) // no automatic trimming
        assertEquals((windowStart % 32000).toShort(), clip.pcm.first())
        assertEquals(((windowStart + clip.pcm.size - 1) % 32000).toShort(), clip.pcm.last())
        // The pulse passes while the screen still says to get ready; the cue comes when recording is already going.
        val firstLead = kinds.first { it.first == "lead" }.second
        val firstCall = kinds.first { it.first == "call" }.second
        assertEquals(windowStart, firstLead)
        assertTrue(firstCall - windowStart >= HandsFreeCallRecording.LEAD_SECONDS * rate - 1280) // at least 1 s kept before "Agora"
        assertTrue(kinds.indexOfFirst { it.first == "ask" } < kinds.indexOfFirst { it.first == "lead" })
        assertTrue(HandsFreeCallRecording.WAIT_MS >= 300) // the 200 ms motor pulse has stopped before the clip starts
    }

    @Test fun onlyKnownSituationsSpeakersAndSizesAreAccepted() {
        assertTrue(CallPlan.valid("far", "other_man", 20))
        assertFalse(CallPlan.valid("beach", "me", 20)); assertFalse(CallPlan.valid("far", "child", 20))
        assertFalse(CallPlan.valid("far", "me", 0)); assertFalse(CallPlan.valid("far", "me", 51))
    }

    @Test fun keptClipsWaitForReviewAreDiscardedOneByOneAndOnlyReleasedOnSend() {
        val dir = java.nio.file.Files.createTempDirectory("kept-test").toFile()
        try {
            fun info(id: String, at: Long) = KeptCall(id, "far", "me", true, at, -30.0, "session-1")
            val a = "00000000-0000-4000-8000-00000000000a"; val b = "00000000-0000-4000-8000-00000000000b"
            val wav = Base64.getEncoder().encodeToString(byteArrayOf(1, 2, 3))
            writeKept(dir, info(b, 20), """{"origin":"guided_call","wav":"$wav"}""".toByteArray())
            writeKept(dir, info(a, 10), """{"origin":"guided_call","wav":"$wav"}""".toByteArray())
            assertEquals(listOf(a, b), keptCalls(dir).map { it.id }); assertEquals("session-1", keptCalls(dir).first().block)
            assertEquals(wav, keptWav(dir, a)); assertNull(keptWav(dir, "../x"))
            // Nothing is queued while kept, even after a restart.
            val scheduled = mutableListOf<String>()
            recoverWakeDataset(dir.parentFile.resolve(dir.name + "-root").also { it.mkdirs(); dir.copyRecursively(it.resolve("e"), true) }, "e") { _, id -> scheduled.add(id) }
            assertTrue(scheduled.isEmpty())
            assertEquals(WakeDatasetQueueFiles(0, 0, 0), wakeDatasetQueueFiles(dir))
            removeKept(dir, listOf(a))
            assertEquals(listOf(b), keptCalls(dir).map { it.id })
            assertEquals(listOf(b), promoteKept(dir))
            assertTrue(keptCalls(dir).isEmpty())
            assertEquals(1, wakeDatasetQueueFiles(dir).pending)
            writeKept(dir, info(a, 30), "{}".toByteArray()); removeKept(dir, null)
            assertTrue(keptCalls(dir).isEmpty()); assertFalse(dir.resolve("$a.keep").exists())
        } finally { dir.deleteRecursively(); dir.parentFile.resolve(dir.name + "-root").deleteRecursively() }
    }

    @Test fun theUploadBodyCarriesTheGuidedLabelsAndNothingFromOtherOrigins() {
        val meta = org.json.JSONObject().put("origin", "guided_call").put("groupId", "g").put("situation", "tv_on").put("speaker", "me").put("withCall", false)
        val body = WakeDatasetClip("e", 0, shortArrayOf(1, 2, 3), meta, "id").payload()
        assertEquals("guided_call", body.getString("origin")); assertEquals("tv_on", body.getString("situation"))
        assertEquals("me", body.getString("speaker")); assertFalse(body.getBoolean("withCall"))
    }
}
