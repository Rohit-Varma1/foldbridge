package com.rohitvarma.foldbridge.accessibility

import java.util.concurrent.atomic.AtomicReference

fun interface AccessibilityEnterInput {
    fun performImeEnter(): Boolean

    fun clickVisibleSendButton(): Boolean = false
}

internal object AccessibilityEnterRouter : AccessibilityEnterInput {
    private val target = AtomicReference<AccessibilityEnterInput?>()

    fun attach(input: AccessibilityEnterInput) {
        target.set(input)
    }

    fun detach(input: AccessibilityEnterInput) {
        target.compareAndSet(input, null)
    }

    override fun performImeEnter(): Boolean = target.get()?.performImeEnter() == true

    override fun clickVisibleSendButton(): Boolean =
        target.get()?.clickVisibleSendButton() == true
}
