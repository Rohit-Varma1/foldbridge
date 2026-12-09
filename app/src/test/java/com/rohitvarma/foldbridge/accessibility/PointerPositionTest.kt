package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.PointerEdge
import org.junit.Assert.assertEquals
import org.junit.Test

class PointerPositionTest {
    @Test
    fun beginsAtCenterAndAppliesRelativeMovement() {
        val position = PointerPosition()

        assertEquals(
            PointerCoordinates(515, 472),
            position.moveBy(dx = 15, dy = -28, width = 1000, height = 1000),
        )
    }

    @Test
    fun clampsExtremeMovementWithoutOverflow() {
        val position = PointerPosition()
        position.center(width = 1848, height = 2448)

        assertEquals(
            PointerCoordinates(1847, 0),
            position.moveBy(Int.MAX_VALUE, Int.MIN_VALUE, width = 1848, height = 2448),
        )
    }

    @Test
    fun reclampsWhenFoldDisplayShrinks() {
        val position = PointerPosition()
        position.moveBy(Int.MAX_VALUE, Int.MAX_VALUE, width = 1848, height = 2448)

        assertEquals(
            PointerCoordinates(903, 2315),
            position.clampTo(width = 904, height = 2316),
        )
    }

    @Test
    fun entersAtLeftEdgeWithMappedVerticalPosition() {
        val position = PointerPosition()

        assertEquals(
            PointerCoordinates(0, 612),
            position.enterAt(
                edge = PointerEdge.LEFT,
                normalizedPosition = 0.25,
                width = 1848,
                height = 2448,
            ),
        )
    }

    @Test
    fun entersAtEveryConfiguredEdgeWithMappedPosition() {
        val position = PointerPosition()

        assertEquals(
            PointerCoordinates(1847, 612),
            position.enterAt(PointerEdge.RIGHT, 0.25, 1848, 2448),
        )
        assertEquals(
            PointerCoordinates(462, 0),
            position.enterAt(PointerEdge.TOP, 0.25, 1848, 2448),
        )
        assertEquals(
            PointerCoordinates(462, 2447),
            position.enterAt(PointerEdge.BOTTOM, 0.25, 1848, 2448),
        )
    }
}
