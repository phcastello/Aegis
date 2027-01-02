package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreeOutputHoldTest {
    @Test fun muteIsZeroAtAnyIndexAndIndexZeroIsZero() {
        assertEquals(true, HandsFreeVolumeZero.of(muted = true, index = 7))
        assertEquals(true, HandsFreeVolumeZero.of(muted = false, index = 0))
    }

    @Test fun indexOneIsAudibleNotZero() {
        // The call stream of many phones has a minimum of 1; that is quiet, not silent.
        assertEquals(false, HandsFreeVolumeZero.of(muted = false, index = 1))
        assertEquals(false, HandsFreeVolumeZero.of(muted = null, index = 1))
    }

    @Test fun unreadableVolumeIsNeverZero() {
        assertNull(HandsFreeVolumeZero.of(muted = false, index = null))
        assertNull(HandsFreeVolumeZero.of(muted = null, index = null))
    }

    @Test fun levelIsZeroForMuteOrIndexZeroAndNullWhenUnreadable() {
        assertEquals(0, HandsFreeVolumeZero.level(muted = true, index = 7))
        assertEquals(0, HandsFreeVolumeZero.level(muted = false, index = 0))
        assertEquals(3, HandsFreeVolumeZero.level(muted = null, index = 3))
        assertNull(HandsFreeVolumeZero.level(muted = false, index = null))
    }

    // null is unreadable, 0 is zero, anything else is the media index.
    private class Fixture(var readings: List<Int?>) {
        var clock = 0L
        var reads = 0
        val held = mutableListOf<Boolean>()
        val volume = mutableListOf<String>()
        var vibrations = 0
        var gaveUp = 0
        val hold = HandsFreeOutputHold(
            readLevel = { readings.getOrNull(reads++) },
            now = { clock },
            onHeld = { held.add(it) },
            onVibrate = { vibrations++ },
            onGaveUp = { gaveUp++ },
            onVolume = { kind, level -> volume.add("$kind:$level") }
        )
        fun sample(afterMs: Long = HANDSFREE_VOLUME_POLL_MS) { clock += afterMs; hold.sample() }
    }

    @Test fun zeroAtFirstSoundHoldsWithOneRead() {
        val f = Fixture(listOf(0))
        f.hold.sample(firstSound = true)
        assertTrue(f.hold.isHeld)
        assertEquals(listOf(true), f.held)
        assertEquals(1, f.vibrations)
        assertEquals(listOf("hold:0"), f.volume)
    }

    @Test fun midSpeechNeedsTwoZeroReadsSoABriefDipDoesNotHold() {
        val f = Fixture(listOf(0, 5, 0, 0))
        f.sample(); assertFalse(f.hold.isHeld)
        f.sample(); assertFalse(f.hold.isHeld)
        f.sample(); assertFalse(f.hold.isHeld)
        f.sample(); assertTrue(f.hold.isHeld)
        assertEquals(listOf(true), f.held)
    }

    @Test fun firstAudibleReadDoesNotFreeTheHoldAnymore() {
        // The reported case: a key press moved media from 0 to 1 and her voice came out at once.
        val f = Fixture(listOf(0, 1, 1))
        f.hold.sample(firstSound = true)
        f.sample(); f.sample()
        assertTrue(f.hold.isHeld)
        assertEquals(listOf(true), f.held)
    }

    @Test fun holdEndsOnlyAfterTheVolumeSettlesAbovezero() {
        val f = Fixture(listOf(0, 1, 2, 2, 2, 2))
        f.hold.sample(firstSound = true)
        f.sample()                       // 0 -> 1 at 250
        f.sample()                       // 1 -> 2 at 500, the last change
        f.sample(); assertTrue("250 ms after the last change is too early", f.hold.isHeld)
        f.sample(); assertTrue("500 ms is still too early", f.hold.isHeld)
        f.sample(); assertFalse("750 ms settled", f.hold.isHeld)
        assertEquals(listOf(true, false), f.held)
        assertEquals(listOf("hold:0", "change:1", "change:2", "release:2"), f.volume)
    }

    @Test fun volumeBackToZeroWhileSettlingKeepsTheHold() {
        val f = Fixture(listOf(0, 3, 0, 3, 3, 3, 3))
        f.hold.sample(firstSound = true)
        repeat(3) { f.sample() }
        assertTrue(f.hold.isHeld)
        repeat(2) { f.sample() }
        assertTrue("the timer restarted at the new change", f.hold.isHeld)
    }

    @Test fun unreadableValueNeverEndsAHoldThatIsOn() {
        val f = Fixture(listOf(0, null, null, null, null))
        f.hold.sample(firstSound = true)
        repeat(4) { f.sample(1000) }
        assertTrue(f.hold.isHeld)
        assertEquals(listOf(true), f.held)
    }

    @Test fun vibrationFiresOncePerAnswerEvenWhenZeroReturns() {
        val f = Fixture(listOf(0, 4, 4, 4, 4, 0, 0))
        f.hold.sample(firstSound = true)
        repeat(4) { f.sample() }
        assertFalse(f.hold.isHeld)
        repeat(2) { f.sample() }
        assertTrue(f.hold.isHeld)
        assertEquals(listOf(true, false, true), f.held)
        assertEquals(1, f.vibrations)
    }

    @Test fun unreadableNeverHolds() {
        val f = Fixture(listOf(null, null, null))
        f.hold.sample(firstSound = true); f.hold.sample(); f.hold.sample()
        assertFalse(f.hold.isHeld)
        assertTrue(f.held.isEmpty())
        assertEquals(0, f.vibrations)
    }

    @Test fun zeroForFortyFiveSecondsGivesUpOnce() {
        val f = Fixture(List(10) { 0 })
        f.hold.sample(firstSound = true)
        f.clock = HandsFreeOutputHold.GIVE_UP_MS - 1
        f.hold.sample()
        assertEquals(0, f.gaveUp)
        f.clock = HandsFreeOutputHold.GIVE_UP_MS
        f.hold.sample()
        assertEquals(1, f.gaveUp)
        assertTrue(f.hold.isOver)
        val readsAtGiveUp = f.reads
        f.hold.sample()
        assertEquals("no volume reads after giving up", readsAtGiveUp, f.reads)
        assertEquals(1, f.gaveUp)
    }

    @Test fun releaseRequiresTwoReadsAndSettleTime() {
        val r = HandsFreeVolumeRelease(600)
        assertFalse(r.settled(2, 0))
        assertFalse(r.settled(2, 500))
        assertTrue(r.settled(2, 600))
        assertFalse("a lower value is a change too", r.settled(1, 700))
        assertTrue(r.settled(1, 1300))
    }
}
