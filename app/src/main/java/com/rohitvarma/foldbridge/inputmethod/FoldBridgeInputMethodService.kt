package com.rohitvarma.foldbridge.inputmethod

import android.content.ComponentName
import android.content.Context
import android.inputmethodservice.InputMethodService
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.Settings
import android.util.Log
import android.view.KeyEvent
import android.view.KeyCharacterMap
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import com.rohitvarma.foldbridge.accessibility.AccessibilityClipboardRouter
import com.rohitvarma.foldbridge.accessibility.AccessibilityEnterRouter
import com.rohitvarma.foldbridge.transport.ClipboardCopyResult
import com.rohitvarma.foldbridge.transport.ClipboardPasteResult
import com.rohitvarma.foldbridge.transport.KeyboardCommand
import com.rohitvarma.foldbridge.transport.KeyboardInput
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference

class FoldBridgeInputMethodService : InputMethodService(), KeyboardInput {
    private val mainHandler = Handler(Looper.getMainLooper())
    private var handBackAttempts = 0
    private var handBackPending = false
    private val handBackCheck = Runnable {
        handBackPending = false
        handBackIfUnowned()
    }

    override fun onCreate() {
        super.onCreate()
        KeyboardInputRouter.attach(this)
        // Android or a stray tap on the keyboard switcher can select this keyboard with no
        // desktop connected at all.
        scheduleHandBack(KeyboardHandBackPolicy.ACTIVATION_GRACE_MS)
    }

    override fun onStartInput(attribute: EditorInfo?, restarting: Boolean) {
        super.onStartInput(attribute, restarting)
        if (!KeyboardInputRouter.isControlActive && !handBackPending) {
            scheduleHandBack(KeyboardHandBackPolicy.ACTIVATION_GRACE_MS)
        }
    }

    override fun onDestroy() {
        KeyboardInputRouter.detach(this)
        mainHandler.removeCallbacksAndMessages(null)
        super.onDestroy()
    }

    override fun onControlEntered() {
        // Called from the transport thread; the check itself re-reads who owns control.
        mainHandler.post {
            handBackPending = false
            mainHandler.removeCallbacks(handBackCheck)
        }
    }

    override fun onControlExited() {
        // A normal desktop return changes the IME over ADB first; this covers a lost ADB link.
        mainHandler.post { scheduleHandBack(KeyboardHandBackPolicy.CONTROL_EXIT_DELAY_MS) }
    }

    override fun onSessionEnded() {
        // If USB or the desktop process disappears abruptly, FoldBridge must recover locally
        // because its invisible keyboard is otherwise left selected.
        mainHandler.post { scheduleHandBack(KeyboardHandBackPolicy.SESSION_END_DELAY_MS) }
    }

    private fun scheduleHandBack(delayMs: Long) {
        handBackAttempts = 0
        handBackPending = true
        mainHandler.removeCallbacks(handBackCheck)
        mainHandler.postDelayed(handBackCheck, delayMs)
    }

    /** Returns the phone to the user's keyboard whenever no desktop owns control. */
    private fun handBackIfUnowned() {
        if (
            !KeyboardHandBackPolicy.shouldHandBack(
                selected = isSelected(this),
                controlActive = KeyboardInputRouter.isControlActive,
            )
        ) {
            return
        }
        handBackAttempts += 1
        val route = runCatching { switchToUserKeyboard() }.getOrElse { "failed_${it.javaClass.simpleName}" }
        Log.i(LOG_TAG, "keyboard_hand_back;attempt=$handBackAttempts;route=$route")
        if (handBackAttempts < KeyboardHandBackPolicy.MAX_ATTEMPTS) {
            // Verified by the next check: it does nothing once another keyboard is selected.
            handBackPending = true
            mainHandler.postDelayed(handBackCheck, KeyboardHandBackPolicy.RETRY_DELAY_MS)
        }
    }

    private fun switchToUserKeyboard(): String {
        // The first attempt asks Android for the previous keyboard; if this one is still
        // selected afterwards, later attempts name a keyboard explicitly.
        if (
            handBackAttempts == 1 &&
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.P &&
            switchToPreviousInputMethod()
        ) {
            return "previous"
        }
        val ownId = ownId(this)
        val manager = getSystemService(InputMethodManager::class.java)
        val enabled = manager.enabledInputMethodList.map { info ->
            KeyboardHandBackPolicy.EnabledKeyboard(
                id = info.id,
                auxiliary = info.subtypeCount > 0 &&
                    (0 until info.subtypeCount).all { info.getSubtypeAt(it).isAuxiliary },
            )
        }
        val target = KeyboardHandBackPolicy.fallbackTarget(
            saved = UserKeyboardMemory.saved(this),
            enabled = enabled,
            ownId = ownId,
        ) ?: return "no_other_keyboard"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            switchInputMethod(target)
        } else {
            @Suppress("DEPRECATION")
            manager.setInputMethod(window?.window?.attributes?.token, target)
        }
        return "explicit"
    }

    override fun onEvaluateInputViewShown(): Boolean {
        super.onEvaluateInputViewShown()
        return false
    }

    override fun commitText(text: String) {
        mainHandler.post { currentInputConnection?.commitText(text, 1) }
    }

    override fun pasteText(text: String): ClipboardPasteResult {
        if (Looper.myLooper() == Looper.getMainLooper()) return pasteTextOnMain(text)

        val result = AtomicReference<ClipboardPasteResult?>()
        val completed = CountDownLatch(1)
        val posted = mainHandler.post {
            try {
                result.set(pasteTextOnMain(text))
            } finally {
                completed.countDown()
            }
        }
        if (!posted) {
            return ClipboardPasteResult(
                false,
                "source=ime;finish=post_rejected;inputLength=${text.length}",
            )
        }
        return if (completed.await(CLIPBOARD_REQUEST_TIMEOUT_MS, TimeUnit.MILLISECONDS)) {
            result.get() ?: ClipboardPasteResult(
                false,
                "source=ime;finish=missing_result;inputLength=${text.length}",
            )
        } else {
            ClipboardPasteResult(
                false,
                "source=ime;finish=timeout;inputLength=${text.length}",
            )
        }
    }

    override fun command(command: KeyboardCommand) {
        mainHandler.post {
            when (command) {
                KeyboardCommand.BACKSPACE -> sendDownUpKeyEvents(KeyEvent.KEYCODE_DEL)
                KeyboardCommand.ENTER -> performPrimaryEditorActionOrNewline()
                KeyboardCommand.NEWLINE -> sendEnterKeyOrCommitNewline(shiftDown = true)
                KeyboardCommand.TAB -> sendDownUpKeyEvents(KeyEvent.KEYCODE_TAB)
                KeyboardCommand.ESCAPE -> sendDownUpKeyEvents(KeyEvent.KEYCODE_ESCAPE)
                KeyboardCommand.DELETE -> sendDownUpKeyEvents(KeyEvent.KEYCODE_FORWARD_DEL)
                KeyboardCommand.ARROW_LEFT -> sendDownUpKeyEvents(KeyEvent.KEYCODE_DPAD_LEFT)
                KeyboardCommand.ARROW_RIGHT -> sendDownUpKeyEvents(KeyEvent.KEYCODE_DPAD_RIGHT)
                KeyboardCommand.ARROW_UP -> sendDownUpKeyEvents(KeyEvent.KEYCODE_DPAD_UP)
                KeyboardCommand.ARROW_DOWN -> sendDownUpKeyEvents(KeyEvent.KEYCODE_DPAD_DOWN)
                KeyboardCommand.HOME -> sendDownUpKeyEvents(KeyEvent.KEYCODE_MOVE_HOME)
                KeyboardCommand.END -> sendDownUpKeyEvents(KeyEvent.KEYCODE_MOVE_END)
                KeyboardCommand.PAGE_UP -> sendDownUpKeyEvents(KeyEvent.KEYCODE_PAGE_UP)
                KeyboardCommand.PAGE_DOWN -> sendDownUpKeyEvents(KeyEvent.KEYCODE_PAGE_DOWN)
                KeyboardCommand.COPY -> currentInputConnection?.performContextMenuAction(android.R.id.copy)
                KeyboardCommand.CUT -> currentInputConnection?.performContextMenuAction(android.R.id.cut)
                KeyboardCommand.PASTE -> currentInputConnection?.performContextMenuAction(android.R.id.paste)
                KeyboardCommand.SELECT_ALL ->
                    currentInputConnection?.performContextMenuAction(android.R.id.selectAll)
            }
        }
    }

    override fun copySelection(cut: Boolean): ClipboardCopyResult {
        if (Looper.myLooper() == Looper.getMainLooper()) return copySelectionOnMain(cut)

        val result = AtomicReference<ClipboardCopyResult?>()
        val completed = CountDownLatch(1)
        val posted = mainHandler.post {
            try {
                result.set(copySelectionOnMain(cut))
            } finally {
                completed.countDown()
            }
        }
        if (!posted) {
            return ClipboardCopyResult(null, "source=ime;finish=post_rejected;resultLength=0")
        }

        val imeResult = if (
            completed.await(CLIPBOARD_REQUEST_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        ) {
            result.get()
                ?: ClipboardCopyResult(null, "source=ime;finish=missing_result;resultLength=0")
        } else {
            ClipboardCopyResult(null, "source=ime;finish=timeout;resultLength=0")
        }
        if (
            !ClipboardCopyRouting.shouldUseAccessibilityFallback(
                imeResult,
                AccessibilityClipboardRouter.isAttached(),
            )
        ) {
            return imeResult
        }

        // Restore the last physically validated order: the active editor gets the
        // normal InputConnection copy action first; Accessibility is only the
        // fallback for rendered/read-only selections outside that editor.
        val accessibilityResult = AccessibilityClipboardRouter.copySelection(cut)
        return accessibilityResult.copy(
            diagnostic = "imeFirst=${imeResult.diagnostic}|fallback=${accessibilityResult.diagnostic}",
        )
    }

    private fun pasteTextOnMain(text: String): ClipboardPasteResult {
        val connection = currentInputConnection ?: return ClipboardPasteResult(
            false,
            "source=ime;finish=no_connection;inputLength=${text.length}",
        )
        val accepted = connection.commitText(text, 1)
        return ClipboardPasteResult(
            accepted,
            "source=ime;finish=${if (accepted) "commit_accepted" else "commit_rejected"}" +
                ";inputLength=${text.length}",
        )
    }

    private fun copySelectionOnMain(cut: Boolean): ClipboardCopyResult {
        val connection = currentInputConnection ?: return ClipboardCopyResult(
            null,
            "source=ime;finish=no_connection;resultLength=0",
        )
        val selected = connection.getSelectedText(0)?.toString()?.takeIf { it.isNotEmpty() }
            ?: return ClipboardCopyResult(
                null,
                "source=ime;finish=no_selection;resultLength=0",
            )
        val action = if (cut) android.R.id.cut else android.R.id.copy
        if (!connection.performContextMenuAction(action)) {
            return ClipboardCopyResult(
                null,
                "source=ime;finish=action_rejected;resultLength=0",
            )
        }
        return ClipboardCopyResult(
            selected,
            "source=ime;finish=action_accepted;resultLength=${selected.length}",
        )
    }

    private fun performPrimaryEditorActionOrNewline() {
        val connection = currentInputConnection ?: return
        // Plain Enter is the user's explicit submit gesture. Prefer one visible,
        // enabled Send button beside the focused editor when the app exposes it.
        // Shift+Enter never reaches this path and remains a newline.
        if (AccessibilityEnterRouter.clickVisibleSendButton()) {
            Log.d(LOG_TAG, "enter: handled by visible Send button")
            return
        }
        // Android 11+ exposes a focused editor's own IME Enter action through
        // Accessibility. Some custom/Compose editors accept that standard action
        // while treating InputConnection.performEditorAction as handled without
        // actually invoking their visible primary action. This explicit key press
        // reads no editor text and falls through unchanged when unavailable.
        if (AccessibilityEnterRouter.performImeEnter()) {
            Log.d(LOG_TAG, "enter: handled by ACTION_IME_ENTER")
            return
        }
        val editorInfo = currentInputEditorInfo
        val action = editorInfo?.actionId
            ?.takeIf { it != 0 }
            ?: editorInfo?.imeOptions?.and(EditorInfo.IME_MASK_ACTION)
        val suppressAction = ((editorInfo?.imeOptions ?: 0) and
            EditorInfo.IME_FLAG_NO_ENTER_ACTION) != 0
        if (
            !suppressAction &&
            action != null &&
            action != EditorInfo.IME_ACTION_NONE &&
            action != EditorInfo.IME_ACTION_UNSPECIFIED &&
            connection.performEditorAction(action)
        ) {
            Log.d(LOG_TAG, "enter: handled by declared editor action $action")
            return
        }
        // Some custom chat composers advertise themselves as multiline/default even though
        // their IME callback understands SEND. Plain Enter is FoldBridge's primary-action
        // key; Shift+Enter remains the explicit newline path.
        if (connection.performEditorAction(EditorInfo.IME_ACTION_SEND)) {
            Log.d(LOG_TAG, "enter: handled by IME_ACTION_SEND")
            return
        }
        // End any pending composing region before the raw key fallback so the page
        // never reads the following Enter as an IME composition confirm rather than
        // a real keydown.
        connection.finishComposingText()
        Log.d(LOG_TAG, "enter: falling back to raw KEYCODE_ENTER")
        if (!sendEnterKey(connection, shiftDown = false)) {
            connection.commitText("\n", 1)
        }
    }

    private fun sendEnterKeyOrCommitNewline(shiftDown: Boolean) {
        val connection = currentInputConnection ?: return
        if (!sendEnterKey(connection, shiftDown)) {
            connection.commitText("\n", 1)
        }
    }

    private fun sendEnterKey(
        connection: android.view.inputmethod.InputConnection,
        shiftDown: Boolean,
    ): Boolean {
        val now = SystemClock.uptimeMillis()
        val metaState = if (shiftDown) KeyEvent.META_SHIFT_ON else 0
        val down = KeyEvent(
            now,
            now,
            KeyEvent.ACTION_DOWN,
            KeyEvent.KEYCODE_ENTER,
            0,
            metaState,
            KeyCharacterMap.VIRTUAL_KEYBOARD,
            0,
            KeyEvent.FLAG_SOFT_KEYBOARD,
            android.view.InputDevice.SOURCE_KEYBOARD,
        )
        val up = KeyEvent.changeAction(down, KeyEvent.ACTION_UP)
        return connection.sendKeyEvent(down) && connection.sendKeyEvent(up)
    }

    companion object {
        private const val LOG_TAG = "FoldBridge"
        private const val CLIPBOARD_REQUEST_TIMEOUT_MS = 750L

        fun ownId(context: Context): String =
            ComponentName(context, FoldBridgeInputMethodService::class.java).flattenToShortString()

        fun isEnabled(context: Context): Boolean {
            val expected = ComponentName(context, FoldBridgeInputMethodService::class.java)
            val manager = context.getSystemService(InputMethodManager::class.java)
            return manager.enabledInputMethodList.any { info ->
                ComponentName(info.packageName, info.serviceName) == expected
            }
        }

        fun isSelected(context: Context): Boolean {
            val selected = Settings.Secure.getString(
                context.contentResolver,
                Settings.Secure.DEFAULT_INPUT_METHOD,
            ) ?: return false
            return ComponentName.unflattenFromString(selected) ==
                ComponentName(context, FoldBridgeInputMethodService::class.java)
        }
    }
}
