package com.rohitvarma.foldbridge.accessibility

internal data class PointerLayerGuardToken(
    val lifecycleGeneration: Int,
    val taskGeneration: Int,
)

/**
 * Keeps the explicit Visual Recents watcher independent from the debounced whole-session event
 * guard. A GestureControl window event must never cancel the bounded watcher that follows an
 * accepted Recents request.
 */
internal class PointerLayerReassertionState {
    private var lifecycleGeneration = 0
    private var visualRecentsWatchGeneration = 0
    private var eventReassertGeneration = 0

    fun beginVisualRecentsWatch(): PointerLayerGuardToken = PointerLayerGuardToken(
        lifecycleGeneration = lifecycleGeneration,
        taskGeneration = ++visualRecentsWatchGeneration,
    )

    fun scheduleEventReassert(): PointerLayerGuardToken = PointerLayerGuardToken(
        lifecycleGeneration = lifecycleGeneration,
        taskGeneration = ++eventReassertGeneration,
    )

    fun isVisualRecentsWatchCurrent(token: PointerLayerGuardToken): Boolean =
        token.lifecycleGeneration == lifecycleGeneration &&
            token.taskGeneration == visualRecentsWatchGeneration

    fun isEventReassertCurrent(token: PointerLayerGuardToken): Boolean =
        token.lifecycleGeneration == lifecycleGeneration &&
            token.taskGeneration == eventReassertGeneration

    fun invalidate() {
        lifecycleGeneration++
    }
}
