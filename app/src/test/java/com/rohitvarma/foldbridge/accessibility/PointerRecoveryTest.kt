package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.EdgeDestination
import com.rohitvarma.foldbridge.transport.PointerEdge
import com.rohitvarma.foldbridge.transport.PointerInput
import com.rohitvarma.foldbridge.transport.PointerReadyResult
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class PointerRecoveryTest {
    private val labels = listOf(EdgeDestination(PointerEdge.RIGHT, "Laptop"))

    @After
    fun tearDown() {
        PointerInputRouter.onSessionEnded()
    }

    @Test
    fun replacementPointerResumesWhereTheCursorWas() {
        val first = FakePointer()
        PointerInputRouter.attach(first)
        PointerInputRouter.enterAt(PointerEdge.RIGHT, 0.5, labels)
        // The overlay records its position as it moves.
        PointerSessionMemory.moved(PointerCoordinates(15, 20))

        // Android recreates the Accessibility service while the desktop still has control.
        PointerInputRouter.detach(first)
        val replacement = FakePointer()
        PointerInputRouter.attach(replacement)

        assertEquals(PointerCoordinates(15, 20), replacement.resumedAt)
        assertEquals(labels, replacement.resumedLabels)
    }

    @Test
    fun resumesEvenWhenTheNewServiceAttachesBeforeTheOldOneLeaves() {
        PointerInputRouter.attach(FakePointer())
        PointerInputRouter.enterAt(PointerEdge.RIGHT, 0.5, labels)
        PointerSessionMemory.moved(PointerCoordinates(40, 90))
        val replacement = FakePointer()

        PointerInputRouter.attach(replacement)

        assertEquals(PointerCoordinates(40, 90), replacement.resumedAt)
    }

    @Test
    fun doesNotResumeAfterControlReturnedOrTheSessionEnded() {
        PointerInputRouter.attach(FakePointer())
        PointerInputRouter.enterAt(PointerEdge.RIGHT, 0.5, labels)
        PointerSessionMemory.moved(PointerCoordinates(15, 20))
        PointerInputRouter.exit()
        val afterExit = FakePointer()
        PointerInputRouter.attach(afterExit)
        assertNull(afterExit.resumedAt)
        assertNull(afterExit.resumedLabels)

        PointerInputRouter.enterAt(PointerEdge.RIGHT, 0.5, labels)
        PointerInputRouter.detach(afterExit)
        // The desktop disconnects while no Accessibility service is attached.
        PointerInputRouter.onSessionEnded()
        val afterSessionEnd = FakePointer()
        PointerInputRouter.attach(afterSessionEnd)
        assertNull(afterSessionEnd.resumedLabels)
    }

    @Test
    fun rejectedEntryIsNotRemembered() {
        PointerInputRouter.attach(FakePointer(ready = false))
        PointerInputRouter.enterAt(PointerEdge.RIGHT, 0.5, labels)
        val replacement = FakePointer()
        PointerInputRouter.attach(replacement)
        assertNull(replacement.resumedLabels)
    }

    private class FakePointer(private val ready: Boolean = true) : PointerInput, RecoverablePointer {
        var resumedAt: PointerCoordinates? = null
        var resumedLabels: List<EdgeDestination>? = null

        override fun moveBy(dx: Int, dy: Int) = Unit

        override fun enterAt(
            edge: PointerEdge,
            normalizedPosition: Double,
            destinations: List<EdgeDestination>,
        ) = PointerReadyResult(ready, "test")

        override fun resumeControl(coordinates: PointerCoordinates?, destinations: List<EdgeDestination>) {
            resumedAt = coordinates
            resumedLabels = destinations
        }
    }
}
