package com.rohitvarma.foldbridge.accessibility

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PointerOverlayLayerPolicyTest {
    @Test
    fun recognizesGestureControlWindowEventsWithoutInspectingContent() {
        assertTrue(
            PointerOverlayLayerPolicy.isGestureControlPackage("com.rohitvarma.gesturecontrol"),
        )
        assertFalse(
            PointerOverlayLayerPolicy.isGestureControlPackage("com.rohitvarma.foldbridge.control"),
        )
        assertFalse(PointerOverlayLayerPolicy.isGestureControlPackage(null))
    }

    @Test
    fun recognizesOnlyGestureControlAccessibilityOverlays() {
        assertTrue(
            PointerOverlayLayerPolicy.isGestureControlAccessibilityOverlay(
                isAccessibilityOverlay = true,
                packageName = "com.rohitvarma.gesturecontrol",
            ),
        )
        assertFalse(
            PointerOverlayLayerPolicy.isGestureControlAccessibilityOverlay(
                isAccessibilityOverlay = false,
                packageName = "com.rohitvarma.gesturecontrol",
            ),
        )
        assertFalse(
            PointerOverlayLayerPolicy.isGestureControlAccessibilityOverlay(
                isAccessibilityOverlay = true,
                packageName = "com.rohitvarma.foldbridge.control",
            ),
        )
    }

    @Test
    fun detectsAWindowAddedAfterTheVisualRecentsRequest() {
        assertTrue(
            PointerOverlayLayerPolicy.hasNewWindow(
                previouslyObservedWindowIds = setOf(2, 7),
                currentWindowIds = setOf(2, 7, 11),
            ),
        )
    }

    @Test
    fun removalsAndStableWindowsDoNotRequestRelayering() {
        assertFalse(
            PointerOverlayLayerPolicy.hasNewWindow(
                previouslyObservedWindowIds = setOf(2, 7),
                currentWindowIds = setOf(2),
            ),
        )
        assertFalse(
            PointerOverlayLayerPolicy.hasNewWindow(
                previouslyObservedWindowIds = setOf(2, 7),
                currentWindowIds = setOf(2, 7),
            ),
        )
    }

    @Test
    fun detectsWhenGestureControlIsAtOrAboveThePointerLayer() {
        assertTrue(
            PointerOverlayLayerPolicy.isPointerBehindGestureControl(
                pointerLayer = 5,
                gestureControlLayers = listOf(2, 6),
            ),
        )
        assertTrue(
            PointerOverlayLayerPolicy.isPointerBehindGestureControl(
                pointerLayer = 5,
                gestureControlLayers = listOf(5),
            ),
        )
        assertFalse(
            PointerOverlayLayerPolicy.isPointerBehindGestureControl(
                pointerLayer = 7,
                gestureControlLayers = listOf(2, 6),
            ),
        )
        assertFalse(
            PointerOverlayLayerPolicy.isPointerBehindGestureControl(
                pointerLayer = null,
                gestureControlLayers = listOf(8),
            ),
        )
    }
}
