package com.rohitvarma.foldbridge.transport

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardSyncStateTest {
    @Test
    fun ignoresEventsOutsideControlSession() {
        val state = ClipboardSyncState()
        state.publish("private old text", "source=test;finish=published;resultLength=16")

        val result = state.poll(0)

        assertFalse(result.active)
        assertEquals(0, result.sequence)
        assertNull(result.text)
    }

    @Test
    fun retainsNewestEventUntilWindowsAcknowledgesItsSequence() {
        val state = ClipboardSyncState()
        state.start()
        state.publish("fresh one", "source=test;finish=stable;resultLength=9")

        val first = state.poll(0)
        val retry = state.poll(0)
        val acknowledged = state.poll(first.sequence)

        assertTrue(first.active)
        assertEquals(1, first.sequence)
        assertEquals("fresh one", first.text)
        assertEquals(first, retry)
        assertNull(acknowledged.text)
        assertEquals("source=android;finish=no_change;resultLength=0", acknowledged.diagnostic)
    }

    @Test
    fun resettingSessionCannotReplayPreviousClipboardText() {
        val state = ClipboardSyncState()
        state.start()
        state.publish("first session", "source=test;finish=stable;resultLength=13")
        state.stop()
        state.start()

        val result = state.poll(0)

        assertTrue(result.active)
        assertEquals(0, result.sequence)
        assertNull(result.text)
    }

    @Test
    fun boundsTextWithoutSplittingSurrogatePair() {
        val state = ClipboardSyncState()
        state.start()
        val oversized = "x".repeat(ProtocolCodec.MAX_CLIPBOARD_CHARS - 1) + "😀tail"
        state.publish(oversized, "source=test;finish=stable")

        assertEquals(ProtocolCodec.MAX_CLIPBOARD_CHARS - 1, state.poll(0).text?.length)
    }
}
