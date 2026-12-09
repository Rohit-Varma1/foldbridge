package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.EdgeDestination
import com.rohitvarma.foldbridge.transport.PointerEdge

internal object EdgeDestinationPolicy {
    const val MIN_BRIGHTNESS_PERCENT = 20
    const val MAX_BRIGHTNESS_PERCENT = 100
    const val DEFAULT_BRIGHTNESS_PERCENT = 40
    private const val ACTIVE_ALPHA = 0.88f

    fun label(destination: EdgeDestination): String = when (destination.edge) {
        PointerEdge.LEFT -> "←  ${destination.label}"
        PointerEdge.RIGHT -> "${destination.label}  →"
        PointerEdge.TOP -> "↑  ${destination.label}"
        PointerEdge.BOTTOM -> "${destination.label}  ↓"
    }

    fun proximity(
        edge: PointerEdge,
        pointerX: Int,
        pointerY: Int,
        width: Int,
        height: Int,
        threshold: Int,
    ): Float {
        if (threshold <= 0 || width <= 0 || height <= 0) return 0f
        val distance = when (edge) {
            PointerEdge.LEFT -> pointerX
            PointerEdge.RIGHT -> width - 1 - pointerX
            PointerEdge.TOP -> pointerY
            PointerEdge.BOTTOM -> height - 1 - pointerY
        }.coerceAtLeast(0)
        return (1f - distance.toFloat() / threshold).coerceIn(0f, 1f)
    }

    fun normalizeBrightnessPercent(value: Int): Int =
        value.coerceIn(MIN_BRIGHTNESS_PERCENT, MAX_BRIGHTNESS_PERCENT)

    fun alpha(brightnessPercent: Int, proximity: Float): Float {
        val idleAlpha = normalizeBrightnessPercent(brightnessPercent) / 100f
        val activeAlpha = maxOf(idleAlpha, ACTIVE_ALPHA)
        return idleAlpha + (activeAlpha - idleAlpha) * proximity.coerceIn(0f, 1f)
    }
}
