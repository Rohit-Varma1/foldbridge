package com.rohitvarma.foldbridge.accessibility

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PointerLayerReassertionStateTest {
    @Test
    fun gestureControlEventDoesNotCancelAcceptedVisualRecentsWatch() {
        val state = PointerLayerReassertionState()
        val visualRecentsWatch = state.beginVisualRecentsWatch()

        state.scheduleEventReassert()

        assertTrue(state.isVisualRecentsWatchCurrent(visualRecentsWatch))
    }

    @Test
    fun laterWindowEventDebouncesOnlyEarlierEventReassertion() {
        val state = PointerLayerReassertionState()
        val first = state.scheduleEventReassert()
        val second = state.scheduleEventReassert()

        assertFalse(state.isEventReassertCurrent(first))
        assertTrue(state.isEventReassertCurrent(second))
    }

    @Test
    fun pointerTeardownCancelsEveryOutstandingLayerGuard() {
        val state = PointerLayerReassertionState()
        val visualRecentsWatch = state.beginVisualRecentsWatch()
        val eventReassertion = state.scheduleEventReassert()

        state.invalidate()

        assertFalse(state.isVisualRecentsWatchCurrent(visualRecentsWatch))
        assertFalse(state.isEventReassertCurrent(eventReassertion))
    }
}
