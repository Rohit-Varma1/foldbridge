package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.EdgeDestination
import com.rohitvarma.foldbridge.transport.PointerInput
import com.rohitvarma.foldbridge.transport.PointerReadyResult
import com.rohitvarma.foldbridge.transport.MouseButton
import com.rohitvarma.foldbridge.transport.PointerEdge
import com.rohitvarma.foldbridge.transport.TouchScrollPhase
import java.util.concurrent.atomic.AtomicReference

object PointerInputRouter : PointerInput {
    private val target = AtomicReference<PointerInput?>()

    /** Attaches a pointer and, if the desktop still has control, resumes it in place. */
    fun attach(pointerInput: PointerInput) {
        target.set(pointerInput)
        val destinations = PointerSessionMemory.activeDestinations ?: return
        (pointerInput as? RecoverablePointer)
            ?.resumeControl(PointerSessionMemory.lastCoordinates, destinations)
    }

    fun detach(pointerInput: PointerInput) {
        target.compareAndSet(pointerInput, null)
    }

    override fun onSessionStarted() {
        PointerSessionMemory.ended()
        target.get()?.onSessionStarted()
    }

    override fun moveBy(dx: Int, dy: Int) {
        target.get()?.moveBy(dx, dy)
    }

    override fun enterAt(edge: PointerEdge, normalizedPosition: Double): PointerReadyResult =
        target.get()?.enterAt(edge, normalizedPosition)
            ?: PointerReadyResult(false, "source=router;finish=no_pointer_service")

    override fun enterAt(
        edge: PointerEdge,
        normalizedPosition: Double,
        destinations: List<EdgeDestination>,
    ): PointerReadyResult =
        (
            target.get()?.enterAt(edge, normalizedPosition, destinations)
                ?: PointerReadyResult(false, "source=router;finish=no_pointer_service")
            ).also { if (it.ready) PointerSessionMemory.entered(destinations) }

    override fun buttonDown(button: MouseButton) {
        target.get()?.buttonDown(button)
    }

    override fun buttonUp(button: MouseButton) {
        target.get()?.buttonUp(button)
    }

    override fun scrollBy(delta: Int) {
        target.get()?.scrollBy(delta)
    }

    override fun touchScroll(phase: TouchScrollPhase, dyDp: Double) {
        target.get()?.touchScroll(phase, dyDp)
    }

    override fun swipeHorizontally(direction: Int) {
        target.get()?.swipeHorizontally(direction)
    }

    override fun exit() {
        PointerSessionMemory.ended()
        target.get()?.exit()
    }

    override fun onSessionEnded() {
        PointerSessionMemory.ended()
        target.get()?.onSessionEnded()
    }
}
