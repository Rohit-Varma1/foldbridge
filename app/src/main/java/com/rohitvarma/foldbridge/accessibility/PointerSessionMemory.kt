package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.EdgeDestination

/**
 * Remembers an active phone-control session across Accessibility service instances. Android
 * can recreate the service while the desktop still has control (an app update, a rebind); the
 * replacement pointer then resumes where the cursor was, with its edge labels, instead of
 * reappearing at the screen centre. [PointerInputRouter] owns the session lifecycle and the
 * pointer overlay records its position.
 */
internal object PointerSessionMemory {
    @Volatile
    private var destinations: List<EdgeDestination>? = null

    @Volatile
    private var coordinates: PointerCoordinates? = null

    /** The labels of the active session, or null when the phone does not have control. */
    val activeDestinations: List<EdgeDestination>? get() = destinations
    val lastCoordinates: PointerCoordinates? get() = coordinates

    fun entered(destinations: List<EdgeDestination>) {
        this.destinations = destinations
    }

    fun moved(coordinates: PointerCoordinates) {
        this.coordinates = coordinates
    }

    fun ended() {
        destinations = null
        coordinates = null
    }
}

/** A pointer that can continue a session a previous Accessibility instance started. */
internal interface RecoverablePointer {
    /** Shows the pointer at [coordinates] (or the centre) with [destinations]; main thread. */
    fun resumeControl(coordinates: PointerCoordinates?, destinations: List<EdgeDestination>)
}
