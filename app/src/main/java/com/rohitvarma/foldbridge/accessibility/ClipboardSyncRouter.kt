package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.ClipboardSyncInput
import com.rohitvarma.foldbridge.transport.ClipboardSyncResult

internal object ClipboardSyncRouter : ClipboardSyncInput {
    private val lock = Any()
    private var target: ClipboardSyncInput? = null
    private var controlSessionRequested = false
    private var revision = 0L

    fun attach(input: ClipboardSyncInput) {
        reconcile(
            synchronized(lock) {
                target = input
                revision++
                snapshotLocked()
            },
        )
    }

    fun detach(input: ClipboardSyncInput) {
        synchronized(lock) {
            if (target === input) {
                target = null
                revision++
            }
        }
    }

    override fun startControlSession() {
        reconcile(
            synchronized(lock) {
                controlSessionRequested = true
                revision++
                snapshotLocked()
            },
        )
    }

    override fun poll(afterSequence: Long): ClipboardSyncResult {
        val currentTarget = synchronized(lock) { target }
        return currentTarget?.poll(afterSequence)
            ?: ClipboardSyncResult(
                active = false,
                sequence = 0,
                text = null,
                diagnostic = "source=accessibility;finish=detached;resultLength=0",
            )
    }

    override fun stopControlSession() {
        reconcile(
            synchronized(lock) {
                controlSessionRequested = false
                revision++
                snapshotLocked()
            },
        )
    }

    /**
     * Applies the latest requested state without holding [lock]. Accessibility callbacks run on
     * Android's main thread, while transport requests run on a socket thread; invoking a service
     * while holding the router lock could otherwise deadlock against a main-thread rebind.
     *
     * A revision check makes overlapping start/stop/rebind calls converge on the newest state.
     * Most importantly, detaching a service does not forget an active Fold-control session, so a
     * replacement AccessibilityService is immediately re-armed when Android reconnects it.
     */
    private fun reconcile(initial: Snapshot) {
        var snapshot = initial
        while (true) {
            val input = snapshot.input ?: return
            if (snapshot.active) {
                input.startControlSession()
            } else {
                input.stopControlSession()
            }

            snapshot = synchronized(lock) {
                if (
                    revision == snapshot.revision &&
                    target === snapshot.input &&
                    controlSessionRequested == snapshot.active
                ) {
                    return
                }
                snapshotLocked()
            }
        }
    }

    private fun snapshotLocked() = Snapshot(target, controlSessionRequested, revision)

    private data class Snapshot(
        val input: ClipboardSyncInput?,
        val active: Boolean,
        val revision: Long,
    )
}
