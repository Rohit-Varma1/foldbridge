package com.rohitvarma.foldbridge.inputmethod

import com.rohitvarma.foldbridge.transport.ClipboardCopyResult
import com.rohitvarma.foldbridge.transport.ClipboardPasteResult
import com.rohitvarma.foldbridge.transport.KeyboardCommand
import com.rohitvarma.foldbridge.transport.KeyboardInput
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

object KeyboardInputRouter : KeyboardInput {
    private val target = AtomicReference<KeyboardInput?>()
    private val controlActive = AtomicBoolean(false)

    /** Kept here because the keyboard service is often created after control was entered. */
    val isControlActive: Boolean get() = controlActive.get()

    fun attach(keyboardInput: KeyboardInput) {
        target.set(keyboardInput)
    }

    fun detach(keyboardInput: KeyboardInput) {
        target.compareAndSet(keyboardInput, null)
    }

    override fun onSessionStarted() {
        target.get()?.onSessionStarted()
    }

    override fun onControlEntered() {
        controlActive.set(true)
        target.get()?.onControlEntered()
    }

    override fun onControlExited() {
        if (controlActive.getAndSet(false)) target.get()?.onControlExited()
    }

    override fun commitText(text: String) {
        target.get()?.commitText(text)
    }

    override fun pasteText(text: String): ClipboardPasteResult =
        target.get()?.pasteText(text)
            ?: ClipboardPasteResult(
                false,
                "source=ime;finish=detached;inputLength=${text.length}",
            )

    override fun command(command: KeyboardCommand) {
        target.get()?.command(command)
    }

    override fun copySelection(cut: Boolean): ClipboardCopyResult =
        target.get()?.copySelection(cut)
            ?: ClipboardCopyResult(null, "source=ime;finish=detached;resultLength=0")

    override fun onSessionEnded() {
        controlActive.set(false)
        target.get()?.onSessionEnded()
    }
}

/**
 * The FoldBridge keyboard draws nothing, so it must never stay selected unless a desktop owns
 * control: otherwise no keyboard appears in any app and nothing on screen leads back.
 */
internal object KeyboardHandBackPolicy {
    /** Covers the moment between the desktop selecting the keyboard and this service starting. */
    const val ACTIVATION_GRACE_MS = 1_000L

    /** The desktop normally restores the user's keyboard itself right after it exits. */
    const val CONTROL_EXIT_DELAY_MS = 3_000L
    const val SESSION_END_DELAY_MS = 500L
    const val RETRY_DELAY_MS = 2_000L
    const val MAX_ATTEMPTS = 3

    data class EnabledKeyboard(val id: String, val auxiliary: Boolean)

    fun shouldHandBack(selected: Boolean, controlActive: Boolean): Boolean =
        selected && !controlActive

    /** True for a keyboard worth remembering as the one to return to. */
    fun isUserKeyboard(id: String?, ownId: String): Boolean =
        !id.isNullOrBlank() && id != "null" && id != ownId

    /**
     * Where to go when Android has no previous keyboard to return to: the remembered one if it
     * is still enabled, otherwise the first other keyboard that can show keys.
     */
    fun fallbackTarget(saved: String?, enabled: List<EnabledKeyboard>, ownId: String): String? {
        val others = enabled.filter { it.id != ownId }
        return others.firstOrNull { it.id == saved }?.id
            ?: others.firstOrNull { !it.auxiliary }?.id
    }
}

internal object ClipboardCopyRouting {
    fun shouldUseAccessibilityFallback(
        imeResult: ClipboardCopyResult,
        accessibilityAttached: Boolean,
    ): Boolean = imeResult.text == null && accessibilityAttached
}
