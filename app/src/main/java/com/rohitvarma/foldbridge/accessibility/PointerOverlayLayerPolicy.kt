package com.rohitvarma.foldbridge.accessibility

internal object PointerOverlayLayerPolicy {
    private const val GESTURE_CONTROL_PACKAGE = "com.rohitvarma.gesturecontrol"

    fun isGestureControlPackage(packageName: String?): Boolean =
        packageName == GESTURE_CONTROL_PACKAGE

    fun isGestureControlAccessibilityOverlay(
        isAccessibilityOverlay: Boolean,
        packageName: String?,
    ): Boolean =
        isAccessibilityOverlay && isGestureControlPackage(packageName)

    fun hasNewWindow(
        previouslyObservedWindowIds: Set<Int>,
        currentWindowIds: Set<Int>,
    ): Boolean = currentWindowIds.any { it !in previouslyObservedWindowIds }

    fun isPointerBehindGestureControl(
        pointerLayer: Int?,
        gestureControlLayers: Collection<Int>,
    ): Boolean = pointerLayer != null && gestureControlLayers.any { it >= pointerLayer }
}
