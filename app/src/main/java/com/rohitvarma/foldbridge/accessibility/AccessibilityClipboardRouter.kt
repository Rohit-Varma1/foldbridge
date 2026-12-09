package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.ClipboardCopyResult
import java.util.concurrent.atomic.AtomicReference

fun interface AccessibilityClipboardInput {
    fun copySelection(cut: Boolean): ClipboardCopyResult
}

internal object AccessibilityClipboardRouter : AccessibilityClipboardInput {
    private val target = AtomicReference<AccessibilityClipboardInput?>()

    fun attach(input: AccessibilityClipboardInput) {
        target.set(input)
    }

    fun detach(input: AccessibilityClipboardInput) {
        target.compareAndSet(input, null)
    }

    fun isAttached(): Boolean = target.get() != null

    override fun copySelection(cut: Boolean): ClipboardCopyResult =
        target.get()?.copySelection(cut)
            ?: ClipboardCopyResult(null, "source=accessibility;finish=detached;resultLength=0")
}
