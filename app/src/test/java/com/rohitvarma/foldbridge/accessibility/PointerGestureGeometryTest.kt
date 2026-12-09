package com.rohitvarma.foldbridge.accessibility

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PointerGestureGeometryTest {
    @Test
    fun horizontalSwipeStartsAtTheCursorAndStaysOnItsRow() {
        val point = PointerCoordinates(500, 800)
        val left = requireNotNull(PointerGestureGeometry.horizontalSwipeLine(-1, point, 1000, 2000))
        val right = requireNotNull(PointerGestureGeometry.horizontalSwipeLine(1, point, 1000, 2000))
        assertEquals(500, left.startX)
        assertEquals(500, right.startX)
        assertEquals(800, left.y)
        assertEquals(800, right.y)
        assertTrue(left.endX < left.startX)
        assertTrue(right.endX > right.startX)
    }

    @Test
    fun horizontalSwipeRespectsSystemInsetsAndInvalidGeometry() {
        val insets = ScrollSafeInsets(left = 50, right = 60, top = 70, bottom = 80)
        val line = requireNotNull(PointerGestureGeometry.horizontalSwipeLine(1, PointerCoordinates(500, 0), 1000, 2000, insets))
        assertEquals(70, line.y)
        assertEquals(939, line.endX)
        assertNull(PointerGestureGeometry.horizontalSwipeLine(0, PointerCoordinates(500, 500), 1000, 2000))
        assertNull(PointerGestureGeometry.horizontalSwipeLine(1, PointerCoordinates(10, 10), 1, 100))
        assertNull(PointerGestureGeometry.horizontalSwipeLine(1, PointerCoordinates(0, 0), 100, 100, ScrollSafeInsets(left = 100)))
        assertNull(PointerGestureGeometry.horizontalSwipeLine(-1, PointerCoordinates(0, 50), 100, 100))
    }

    @Test
    fun recognizesOnlyClicksInsideTheRealStatusBarInset() {
        assertTrue(
            PointerGestureGeometry.isStatusBarClick(
                PointerCoordinates(900, 50),
                width = 1848,
                height = 2448,
                statusBarInset = 96,
            ),
        )
        assertTrue(
            !PointerGestureGeometry.isStatusBarClick(
                PointerCoordinates(900, 96),
                width = 1848,
                height = 2448,
                statusBarInset = 96,
            ),
        )
        assertTrue(
            !PointerGestureGeometry.isStatusBarClick(
                PointerCoordinates(900, 0),
                width = 1848,
                height = 2448,
                statusBarInset = 0,
            ),
        )
    }

    @Test
    fun wheelDownCreatesUpwardSwipeThroughPointerRegion() {
        val line = requireNotNull(
            PointerGestureGeometry.scrollLine(
                delta = -120,
                coordinates = PointerCoordinates(500, 1200),
                width = 1848,
                height = 2448,
                density = 2f,
            ),
        )

        assertEquals(500, line.x)
        assertTrue(line.startY > line.endY)
        assertTrue(1200 in line.endY..line.startY)
    }

    @Test
    fun wheelUpCreatesDownwardSwipeAndClampsAtTop() {
        val line = requireNotNull(
            PointerGestureGeometry.scrollLine(
                delta = 120,
                coordinates = PointerCoordinates(80, 0),
                width = 1848,
                height = 2448,
                density = 2f,
            ),
        )

        assertEquals(0, line.startY)
        assertTrue(line.endY > line.startY)
    }

    @Test
    fun ignoresZeroDeltaOrDegenerateDisplay() {
        assertNull(
            PointerGestureGeometry.scrollLine(0, PointerCoordinates(0, 0), 100, 100, 1f),
        )
        assertNull(
            PointerGestureGeometry.scrollLine(120, PointerCoordinates(0, 0), 1, 1, 1f),
        )
    }

    @Test
    fun wheelDownNeverStartsInsideBottomSystemGestureRegion() {
        val line = requireNotNull(
            PointerGestureGeometry.scrollLine(
                delta = -120,
                coordinates = PointerCoordinates(924, 2447),
                width = 1848,
                height = 2448,
                density = 2f,
                safeInsets = ScrollSafeInsets(top = 96, bottom = 160),
            ),
        )

        assertTrue(line.startY <= 2447 - 160)
        assertTrue(line.endY >= 96)
        assertTrue(line.startY > line.endY)
    }

    @Test
    fun wheelUpNeverStartsInsideTopSystemRegion() {
        val line = requireNotNull(
            PointerGestureGeometry.scrollLine(
                delta = 120,
                coordinates = PointerCoordinates(0, 0),
                width = 1848,
                height = 2448,
                density = 2f,
                safeInsets = ScrollSafeInsets(left = 48, top = 120, right = 48, bottom = 160),
            ),
        )

        assertEquals(48, line.x)
        assertEquals(120, line.startY)
        assertTrue(line.endY <= 2447 - 160)
    }

    @Test
    fun touchScrollStartsAtPointerWithRoomToTravel() {
        val insets = ScrollSafeInsets(top = 100, bottom = 200)
        // Usable height 100..2209 (2109 px); 45% room = 949 px.
        val middle = PointerGestureGeometry.touchScrollStart(PointerCoordinates(500, 1200), 10.0, 1080, 2410, insets)
        assertEquals(PointerCoordinates(500, 1200), middle)
        // Finger moving down from near the bottom: lifted to leave room below.
        val nearBottom = PointerGestureGeometry.touchScrollStart(PointerCoordinates(500, 2100), 10.0, 1080, 2410, insets)
        assertEquals(PointerCoordinates(500, 2209 - 949), nearBottom)
        // Finger moving up from near the top: lowered to leave room above.
        val nearTop = PointerGestureGeometry.touchScrollStart(PointerCoordinates(500, 150), -10.0, 1080, 2410, insets)
        assertEquals(PointerCoordinates(500, 100 + 949), nearTop)
        assertEquals(null, PointerGestureGeometry.touchScrollStart(PointerCoordinates(500, 150), 0.0, 1080, 2410, insets))
    }

    @Test
    fun touchScrollStopsAtTheUsableEdge() {
        val insets = ScrollSafeInsets(top = 100, bottom = 200)
        assertEquals(1300.0, PointerGestureGeometry.touchScrollNextY(1200.0, 100.0, 1080, 2410, insets), 0.0)
        assertEquals(2209.0, PointerGestureGeometry.touchScrollNextY(2100.0, 500.0, 1080, 2410, insets), 0.0)
        assertEquals(100.0, PointerGestureGeometry.touchScrollNextY(300.0, -900.0, 1080, 2410, insets), 0.0)
    }
}
