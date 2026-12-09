package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.PointerEdge
import kotlin.math.roundToInt

internal data class PointerCoordinates(val x: Int, val y: Int)

internal class PointerPosition {
    private var current: PointerCoordinates? = null

    fun center(width: Int, height: Int): PointerCoordinates =
        PointerCoordinates(safeSize(width) / 2, safeSize(height) / 2)
            .also { current = it }

    fun enterAt(
        edge: PointerEdge,
        normalizedPosition: Double,
        width: Int,
        height: Int,
    ): PointerCoordinates {
        val safeWidth = safeSize(width)
        val safeHeight = safeSize(height)
        val horizontal =
            (normalizedPosition.coerceIn(0.0, 1.0) * (safeWidth - 1)).roundToInt()
        val vertical =
            (normalizedPosition.coerceIn(0.0, 1.0) * (safeHeight - 1)).roundToInt()
        return when (edge) {
            PointerEdge.LEFT -> PointerCoordinates(0, vertical)
            PointerEdge.RIGHT -> PointerCoordinates(safeWidth - 1, vertical)
            PointerEdge.TOP -> PointerCoordinates(horizontal, 0)
            PointerEdge.BOTTOM -> PointerCoordinates(horizontal, safeHeight - 1)
        }.also { current = it }
    }

    fun moveBy(dx: Int, dy: Int, width: Int, height: Int): PointerCoordinates {
        val safeWidth = safeSize(width)
        val safeHeight = safeSize(height)
        val start = current ?: center(safeWidth, safeHeight)
        return PointerCoordinates(
            x = (start.x.toLong() + dx)
                .coerceIn(0, (safeWidth - 1).toLong())
                .toInt(),
            y = (start.y.toLong() + dy)
                .coerceIn(0, (safeHeight - 1).toLong())
                .toInt(),
        ).also { current = it }
    }

    fun moveTo(coordinates: PointerCoordinates, width: Int, height: Int): PointerCoordinates =
        PointerCoordinates(
            coordinates.x.coerceIn(0, safeSize(width) - 1),
            coordinates.y.coerceIn(0, safeSize(height) - 1),
        ).also { current = it }

    fun clampTo(width: Int, height: Int): PointerCoordinates {
        val safeWidth = safeSize(width)
        val safeHeight = safeSize(height)
        val start = current ?: center(safeWidth, safeHeight)
        return PointerCoordinates(
            start.x.coerceIn(0, safeWidth - 1),
            start.y.coerceIn(0, safeHeight - 1),
        ).also { current = it }
    }

    private fun safeSize(value: Int): Int = value.coerceAtLeast(1)
}
