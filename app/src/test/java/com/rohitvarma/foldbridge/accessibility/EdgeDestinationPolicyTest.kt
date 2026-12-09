package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.EdgeDestination
import com.rohitvarma.foldbridge.transport.PointerEdge
import org.junit.Assert.assertEquals
import org.junit.Test

class EdgeDestinationPolicyTest {
    @Test
    fun pointsLabelsTowardTheirRealExitEdges() {
        assertEquals(
            "←  Laptop",
            EdgeDestinationPolicy.label(EdgeDestination(PointerEdge.LEFT, "Laptop")),
        )
        assertEquals(
            "Monitor  →",
            EdgeDestinationPolicy.label(EdgeDestination(PointerEdge.RIGHT, "Monitor")),
        )
    }

    @Test
    fun keepsLabelsVisibleAndProvidesBoundedEdgeEmphasis() {
        assertEquals(
            1f,
            EdgeDestinationPolicy.proximity(PointerEdge.LEFT, 0, 500, 1000, 2000, 100),
            0.001f,
        )
        assertEquals(
            0.5f,
            EdgeDestinationPolicy.proximity(PointerEdge.RIGHT, 949, 500, 1000, 2000, 100),
            0.001f,
        )
        assertEquals(
            0f,
            EdgeDestinationPolicy.proximity(PointerEdge.TOP, 500, 500, 1000, 2000, 100),
            0.001f,
        )
    }

    @Test
    fun boundsSavedBrightnessAndAppliesItLive() {
        assertEquals(20, EdgeDestinationPolicy.normalizeBrightnessPercent(0))
        assertEquals(67, EdgeDestinationPolicy.normalizeBrightnessPercent(67))
        assertEquals(100, EdgeDestinationPolicy.normalizeBrightnessPercent(120))
        assertEquals(
            0.4f,
            EdgeDestinationPolicy.alpha(EdgeDestinationPolicy.DEFAULT_BRIGHTNESS_PERCENT, 0f),
            0.001f,
        )
        assertEquals(0.88f, EdgeDestinationPolicy.alpha(40, 1f), 0.001f)
        assertEquals(1f, EdgeDestinationPolicy.alpha(100, 0f), 0.001f)
        assertEquals(0.64f, EdgeDestinationPolicy.alpha(40, 0.5f), 0.001f)
    }
}
