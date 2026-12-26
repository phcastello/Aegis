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

    private class Fixture(var readings: List<Boolean?>) {
        var clock = 0L
        var reads = 0
        val held = mutableListOf<Boolean>()
        var vibrations = 0
        var gaveUp = 0
        val hold = HandsFreeOutputHold(
            readZero = { readings.getOrNull(reads++) },
            now = { clock },
            onHeld = { held.add(it) },
            onVibrate = { vibrations++ },
            onGaveUp = { gaveUp++ }
        )
    }

    @Test fun zeroAtFirstSoundHoldsWithOneRead() {
        val f = Fixture(listOf(true))
        f.hold.sample(firstSound = true)
        assertTrue(f.hold.isHeld)
        assertEquals(listOf(true), f.held)
        assertEquals(1, f.vibrations)
    }

    @Test fun midSpeechNeedsTwoZeroReadsSoABriefDipDoesNotHold() {
        val f = Fixture(listOf(true, false, true, true))
        f.hold.sample(); assertFalse(f.hold.isHeld)
        f.hold.sample(); assertFalse(f.hold.isHeld)
        f.hold.sample(); assertFalse(f.hold.isHeld)
        f.hold.sample(); assertTrue(f.hold.isHeld)
        assertEquals(listOf(true), f.held)
    }

    @Test fun firstNonzeroReadFreesAndVibrationFiresOncePerAnswer() {
        val f = Fixture(listOf(true, true, false, true, true))
        f.hold.sample(firstSound = true)
        f.hold.sample()
        assertEquals(listOf(true), f.held)
        f.hold.sample()
        assertEquals(listOf(true, false), f.held)
        assertFalse(f.hold.isHeld)
        f.hold.sample(); f.hold.sample()
        assertEquals(listOf(true, false, true), f.held)
        assertEquals("vibration fires once even when zero toggles", 1, f.vibrations)
    }

    @Test fun unreadableNeverHolds() {
        val f = Fixture(listOf(null, null, null))
        f.hold.sample(firstSound = true); f.hold.sample(); f.hold.sample()
        assertFalse(f.hold.isHeld)
        assertTrue(f.held.isEmpty())
        assertEquals(0, f.vibrations)
    }

    @Test fun zeroForFortyFiveSecondsGivesUpOnce() {
        val f = Fixture(List(10) { true })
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
}
