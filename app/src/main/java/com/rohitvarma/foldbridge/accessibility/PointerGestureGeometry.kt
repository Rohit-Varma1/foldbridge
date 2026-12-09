package com.rohitvarma.foldbridge.accessibility

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

internal data class ScrollLine(
    val x: Int,
    val startY: Int,
    val endY: Int,
)

internal data class HorizontalSwipeLine(val startX: Int, val endX: Int, val y: Int)

internal data class ScrollSafeInsets(
    val left: Int = 0,
    val top: Int = 0,
    val right: Int = 0,
    val bottom: Int = 0,
)

internal object PointerGestureGeometry {
    fun horizontalSwipeLine(
        direction: Int,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        safeInsets: ScrollSafeInsets = ScrollSafeInsets(),
    ): HorizontalSwipeLine? {
        if (direction !in listOf(-1, 1) || width <= 1 || height <= 1) return null
        val left = safeInsets.left.coerceIn(0, width - 1)
        val right = (width - 1 - safeInsets.right).coerceIn(left, width - 1)
        val top = safeInsets.top.coerceIn(0, height - 1)
        val bottom = (height - 1 - safeInsets.bottom).coerceIn(top, height - 1)
        // Start at the target, never slide the starting point onto a neighboring item.
        val start = coordinates.x.coerceIn(left, right)
        val distance = ((right - left) * 0.7).roundToInt()
        val end = (start + direction * distance).coerceIn(left, right)
        if (abs(end - start) < 2) return null
        return HorizontalSwipeLine(start, end, coordinates.y.coerceIn(top, bottom))
    }

    fun isStatusBarClick(
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        statusBarInset: Int,
    ): Boolean =
        width > 0 &&
            height > 0 &&
            statusBarInset > 0 &&
            coordinates.x in 0 until width &&
            coordinates.y in 0 until min(statusBarInset, height)

    fun scrollLine(
        delta: Int,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        density: Float,
        safeInsets: ScrollSafeInsets = ScrollSafeInsets(),
    ): ScrollLine? {
        if (delta == 0 || width <= 1 || height <= 1) return null

        val safeLeft = safeInsets.left.coerceIn(0, width - 1)
        val safeRight = (width - 1 - safeInsets.right).coerceIn(safeLeft, width - 1)
        val safeTop = safeInsets.top.coerceIn(0, height - 1)
        val safeBottom = (height - 1 - safeInsets.bottom).coerceIn(safeTop, height - 1)
        val safeHeight = safeBottom - safeTop + 1
        if (safeHeight <= 1) return null

        val wheelSteps = max(0.25, abs(delta.toLong()) / WHEEL_DELTA.toDouble())
        val distance = min(
            safeHeight * MAX_SCROLL_SCREEN_FRACTION,
            max(MIN_SCROLL_DP * density, wheelSteps.toFloat() * SCROLL_PER_STEP_DP * density),
        ).roundToInt().coerceIn(1, safeHeight - 1)
        val x = coordinates.x.coerceIn(safeLeft, safeRight)
        val pointerY = coordinates.y.coerceIn(safeTop, safeBottom)

        return if (delta > 0) {
            val startY = (pointerY - distance / 2)
                .coerceIn(safeTop, max(safeTop, safeBottom - distance))
            ScrollLine(x, startY, startY + distance)
        } else {
            val startY = (pointerY + distance / 2)
                .coerceIn(safeTop + distance, safeBottom)
            ScrollLine(x, startY, startY - distance)
        }
    }

    /**
     * Where a finger-like trackpad scroll puts its touch down: at the pointer, moved just enough
     * to leave [TOUCH_SCROLL_MIN_ROOM] of the usable height in the direction it travels.
     */
    fun touchScrollStart(
        coordinates: PointerCoordinates,
        dyPx: Double,
        width: Int,
        height: Int,
        safeInsets: ScrollSafeInsets = ScrollSafeInsets(),
    ): PointerCoordinates? {
        if (dyPx == 0.0 || width <= 1 || height <= 1) return null
        val bounds = touchScrollBounds(width, height, safeInsets) ?: return null
        val x = coordinates.x.coerceIn(bounds.left, bounds.right)
        var y = coordinates.y.coerceIn(bounds.top, bounds.bottom)
        val room = ((bounds.bottom - bounds.top) * TOUCH_SCROLL_MIN_ROOM).roundToInt()
        if (dyPx > 0 && bounds.bottom - y < room) y = bounds.bottom - room
        if (dyPx < 0 && y - bounds.top < room) y = bounds.top + room
        return PointerCoordinates(x, y.coerceIn(bounds.top, bounds.bottom))
    }

    /** The next finger height, kept inside the usable area (it stops at the edge). */
    fun touchScrollNextY(
        currentY: Double,
        dyPx: Double,
        width: Int,
        height: Int,
        safeInsets: ScrollSafeInsets = ScrollSafeInsets(),
    ): Double {
        val bounds = touchScrollBounds(width, height, safeInsets) ?: return currentY
        return (currentY + dyPx).coerceIn(bounds.top.toDouble(), bounds.bottom.toDouble())
    }

    private data class TouchScrollBounds(val left: Int, val top: Int, val right: Int, val bottom: Int)

    private fun touchScrollBounds(width: Int, height: Int, safeInsets: ScrollSafeInsets): TouchScrollBounds? {
        val left = safeInsets.left.coerceIn(0, width - 1)
        val right = (width - 1 - safeInsets.right).coerceIn(left, width - 1)
        val top = safeInsets.top.coerceIn(0, height - 1)
        val bottom = (height - 1 - safeInsets.bottom).coerceIn(top, height - 1)
        return if (bottom - top < 2) null else TouchScrollBounds(left, top, right, bottom)
    }

    private const val TOUCH_SCROLL_MIN_ROOM = 0.45
    private const val WHEEL_DELTA = 120
    private const val MIN_SCROLL_DP = 72f
    private const val SCROLL_PER_STEP_DP = 150f
    private const val MAX_SCROLL_SCREEN_FRACTION = 0.45f
}
