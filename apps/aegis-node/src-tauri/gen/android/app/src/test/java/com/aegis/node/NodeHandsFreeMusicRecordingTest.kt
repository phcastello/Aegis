package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NodeHandsFreeMusicRecordingTest {
    private class Phone(var playing: Boolean = true) : MusicTestHost {
        var releases = 0
        var screenOn = false
        val opened = mutableListOf<MusicWay>()
        var onSleep: () -> Unit = {}
        var onRead: () -> Unit = {}
        override fun readiness(): String? = null
        override fun inCall() = false
        override fun state() = MusicAudioState(0, 12, 15, false, "media=true", playing)
        override fun reference() = MusicReference(false, 0, 0, null)
        override fun acquireListening() = true
        override fun releaseListening() { releases++ }
        override fun sleep(ms: Long) = onSleep()
        override fun keepScreenOn(on: Boolean) { screenOn = on }
        override fun open(way: MusicWay): MusicOpen {
            opened.add(way)
            return MusicOpen.Ready(ProbedCapture(
                source = { buffer, count -> onRead(); for (i in 0 until count) buffer[i] = 1000; count },
                routed = { 7 }, effectActive = { true }, silenced = { false }, release = {}))
        }
    }

    private fun engine(phone: Phone, saved: MutableList<MusicClip>, startAt: Int = 0, on: Boolean = true, done: MutableList<Int> = mutableListOf()) =
        HandsFreeMusicRecording(phone, "s", startAt, { on }, { saved.add(it) }) { done.add(it) }

    @Test fun thirtyCallsInThreeBlocksWithOneMusicOnlyExampleEachAndOnlyTheMeasuredWay() {
        val phone = Phone(); val saved = mutableListOf<MusicClip>()
        val engine = engine(phone, saved).also { it.run() }
        assertEquals("finished", engine.status)
        assertEquals(30, saved.count { it.withCall }); assertEquals(3, saved.count { !it.withCall })
        assertEquals(listOf(MusicWay.COMMUNICATION_AEC_MODE), phone.opened.distinct())
        assertEquals(listOf("calm", "singing", "heavy"), saved.filter { !it.withCall }.sortedBy { it.block }.map { it.kind })
        assertEquals(setOf(1, 2, 3), saved.map { it.distance }.toSet())
        assertTrue(saved.all { it.pcm.size == HandsFreeMusicRecording.KEEP_SAMPLES })
        assertEquals(saved.size, saved.map { it.id }.toSet().size)
        assertEquals(1, phone.releases); assertFalse(phone.screenOn)
    }

    @Test fun pausingKeepsTheCountAndContinuingDoesNotRepeatOrDuplicateACall() {
        val phone = Phone(); val first = mutableListOf<MusicClip>(); val counts = mutableListOf<Int>()
        lateinit var one: HandsFreeMusicRecording
        one = engine(phone, first, done = counts)
        var reads = 0
        phone.onRead = { if (++reads == 700) one.cancel("stopped") }
        one.run()
        assertEquals("stopped", one.status); assertEquals(1, phone.releases)
        val doneNow = counts.last()
        assertTrue(doneNow in 1..29)
        val second = mutableListOf<MusicClip>()
        phone.onRead = {}
        engine(phone, second, startAt = doneNow).also { it.run(); assertEquals("finished", it.status) }
        assertEquals(30, (first + second).filter { it.withCall }.map { it.id }.toSet().size)
    }

    @Test fun withoutCollectionOrMusicNothingIsRecordedAndTheListeningComesBack() {
        val saved = mutableListOf<MusicClip>()
        val off = engine(Phone(), saved, on = false).also { it.run() }
        assertEquals("no_collection", off.reason)
        val phone = Phone(playing = false)
        val silent = engine(phone, saved).also { it.run() }
        assertEquals("no_music", silent.reason); assertEquals(1, phone.releases)
        assertTrue(saved.isEmpty())
    }

    @Test fun theKeptPieceFollowsTheVoiceNotTheSilence() {
        val pcm = ShortArray(64000)
        for (i in 48000 until 49600) pcm[i] = 9000
        val kept = HandsFreeMusicRecording.cut(pcm)
        assertEquals(HandsFreeMusicRecording.KEEP_SAMPLES, kept.size)
        assertTrue(kept.any { it.toInt() == 9000 })
    }
}
