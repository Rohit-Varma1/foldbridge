package com.rohitvarma.foldbridge.accessibility

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.AccessibilityServiceInfo
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ClipboardManager
import android.content.res.Configuration
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.graphics.Rect
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityManager
import android.view.accessibility.AccessibilityNodeInfo
import com.rohitvarma.foldbridge.transport.AndroidAction
import com.rohitvarma.foldbridge.transport.AndroidActionInput
import com.rohitvarma.foldbridge.transport.ClipboardCopyResult
import com.rohitvarma.foldbridge.transport.ClipboardSyncInput
import com.rohitvarma.foldbridge.transport.ClipboardSyncResult
import com.rohitvarma.foldbridge.transport.ClipboardSyncState
import java.util.ArrayDeque
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.atomic.AtomicInteger

class FoldBridgeAccessibilityService : AccessibilityService(), AndroidActionInput,
    AccessibilityClipboardInput, AccessibilityEnterInput, ClipboardSyncInput {
    private lateinit var pointerOverlay: PointerOverlay
    private lateinit var visualRecentsLauncher: GestureControlVisualRecentsLauncher
    private val mainHandler = Handler(Looper.getMainLooper())
    private val clipboardSyncState = ClipboardSyncState()
    private val clipboardSyncSessionGeneration = AtomicInteger()
    private val clipboardSyncEventGeneration = AtomicInteger()
    private var clipboardSyncListener: ClipboardManager.OnPrimaryClipChangedListener? = null
    private var clipboardSyncBaselineTimestamp: Long? = null
    private var clipboardSyncBaselineText: String? = null

    override fun onServiceConnected() {
        super.onServiceConnected()
        serviceInfo = serviceInfo.apply {
            eventTypes = eventTypes or AccessibilityEvent.TYPE_WINDOWS_CHANGED
            flags = flags or
                AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS or
                AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS or
                AccessibilityServiceInfo.FLAG_INCLUDE_NOT_IMPORTANT_VIEWS
        }
        if (::pointerOverlay.isInitialized) {
            // A repeated connection must not leave the previous cursor on screen.
            PointerInputRouter.detach(pointerOverlay)
            pointerOverlay.close()
        }
        pointerOverlay = PointerOverlay(this)
        visualRecentsLauncher = GestureControlVisualRecentsLauncher(this, mainHandler)
        PointerInputRouter.attach(pointerOverlay)
        AndroidActionRouter.attach(this)
        AccessibilityClipboardRouter.attach(this)
        ClipboardSyncRouter.attach(this)
        AccessibilityEnterRouter.attach(this)
        publishStatus()
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (
            event?.eventType == AccessibilityEvent.TYPE_WINDOWS_CHANGED &&
            ::pointerOverlay.isInitialized &&
            PointerOverlayLayerPolicy.isGestureControlPackage(event.packageName?.toString())
        ) {
            pointerOverlay.onGestureControlWindowsChanged()
        }
    }

    override fun onInterrupt() = Unit

    override fun perform(action: AndroidAction) {
        mainHandler.post {
            if (action == AndroidAction.APP_SEARCH) {
                val launchIntent = packageManager
                    .getLaunchIntentForPackage(APP_SEARCH_PACKAGE)
                    ?.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                val launched = launchIntent != null && runCatching {
                    startActivity(launchIntent)
                }.onFailure { error ->
                    Log.w(LOG_TAG, "App Search launch failed", error)
                }.isSuccess
                if (launched) {
                    Log.d(LOG_TAG, "App Search opened through the live FoldBridge session")
                } else {
                    Log.w(LOG_TAG, "App Search is unavailable")
                }
                return@post
            }
            if (action == AndroidAction.RECENTS) {
                val gestureControlWindowsBeforeRequest =
                    pointerOverlay.gestureControlOverlayWindowIds()
                visualRecentsLauncher.show { accepted ->
                    if (accepted) {
                        Log.d(LOG_TAG, "GestureControl Visual Recents opened")
                        pointerOverlay.keepAboveGestureControlVisualRecents(
                            gestureControlWindowsBeforeRequest,
                        )
                    } else if (!performGlobalAction(GLOBAL_ACTION_RECENTS)) {
                        Log.w(LOG_TAG, "Android action unavailable: ${action.wireName}")
                    }
                }
                return@post
            }
            if (action == AndroidAction.PREVIOUS_APP) {
                // Android's own quick switch: Recents twice in a row returns to the last app.
                val opened = performGlobalAction(GLOBAL_ACTION_RECENTS)
                if (!opened) {
                    Log.w(LOG_TAG, "Android action unavailable: ${action.wireName}")
                    return@post
                }
                mainHandler.postDelayed({
                    val switched = performGlobalAction(GLOBAL_ACTION_RECENTS)
                    Log.d(LOG_TAG, "Android action performed: action=${action.wireName};accepted=$switched")
                }, PREVIOUS_APP_SECOND_PRESS_MS)
                return@post
            }
            val globalAction = when (action) {
                AndroidAction.BACK -> GLOBAL_ACTION_BACK
                AndroidAction.HOME -> GLOBAL_ACTION_HOME
                AndroidAction.NOTIFICATIONS -> GLOBAL_ACTION_NOTIFICATIONS
                AndroidAction.PREVIOUS_APP -> error("Previous app is routed before system actions")
                AndroidAction.RECENTS -> error("Recents is routed before system actions")
                AndroidAction.APP_SEARCH -> error("App Search is routed before system actions")
            }
            val accepted = performGlobalAction(globalAction)
            Log.d(LOG_TAG, "Android action performed: action=${action.wireName};accepted=$accepted")
            if (!accepted) {
                Log.w(LOG_TAG, "Android action unavailable: ${action.wireName}")
            }
        }
    }

    override fun performImeEnter(): Boolean {
        if (
            Build.VERSION.SDK_INT < Build.VERSION_CODES.R ||
            Looper.myLooper() != Looper.getMainLooper()
        ) return false

        val action = AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER
        val roots = buildList {
            rootInActiveWindow?.let(::add)
            interactiveRoots().forEach { root ->
                if (none { it.windowId == root.windowId }) add(root)
            }
        }
        val target = roots
            .asSequence()
            .mapNotNull { it.findFocus(AccessibilityNodeInfo.FOCUS_INPUT) }
            .firstOrNull { node ->
                node.isVisibleToUser &&
                    node.isEditable &&
                    node.actionList.any { it.id == action.id }
            }
        if (target == null) {
            Log.d(LOG_TAG, "enter: no focused editable node exposes ACTION_IME_ENTER")
            return false
        }
        val performed = target.performAction(action.id)
        Log.d(LOG_TAG, "enter: ACTION_IME_ENTER performAction=$performed")
        return performed
    }

    override fun clickVisibleSendButton(): Boolean {
        if (Looper.myLooper() != Looper.getMainLooper()) return false

        for (root in interactiveRoots()) {
            // A focused-editor anchor sharpens the position heuristic when available, but it
            // must not gate the search: Chrome-rendered composers frequently never report
            // FOCUS_INPUT through Accessibility even though their IME connection works fine,
            // which previously made this method silently find nothing to click.
            val focusedEditor = root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)
                ?.takeIf { it.isVisibleToUser && it.isEditable }
            val editorBounds = focusedEditor?.let { Rect().also(it::getBoundsInScreen) }
            val candidate = findVisibleSendButton(root, editorBounds)
            if (candidate == null) {
                Log.d(LOG_TAG, "enter: no visible Send button candidate in window")
                continue
            }
            if (performClick(candidate)) {
                Log.d(LOG_TAG, "enter: clicked visible Send button")
                return true
            }
            Log.d(LOG_TAG, "enter: Send button candidate found but click was rejected")
        }
        return false
    }

    override fun startControlSession() {
        clipboardSyncState.start()
        val generation = clipboardSyncSessionGeneration.incrementAndGet()
        clipboardSyncEventGeneration.incrementAndGet()
        val setupCompleted = runOnMainBlocking {
            if (clipboardSyncSessionGeneration.get() != generation) {
                return@runOnMainBlocking
            }
            val clipboard = getSystemService(ClipboardManager::class.java)
            removeClipboardSyncListener(clipboard)
            clipboardSyncBaselineTimestamp = clipboardTimestamp(clipboard)
            clipboardSyncBaselineText = readClipboardText(clipboard)
            val listener = ClipboardManager.OnPrimaryClipChangedListener {
                scheduleClipboardSyncRead(generation, clipboard)
            }
            clipboardSyncListener = listener
            clipboard.addPrimaryClipChangedListener(listener)
        }
        if (!setupCompleted) {
            clipboardSyncState.stop()
            clipboardSyncSessionGeneration.incrementAndGet()
            clipboardSyncEventGeneration.incrementAndGet()
        }
    }

    override fun poll(afterSequence: Long): ClipboardSyncResult =
        clipboardSyncState.poll(afterSequence)

    override fun stopControlSession() {
        clipboardSyncState.stop()
        clipboardSyncSessionGeneration.incrementAndGet()
        clipboardSyncEventGeneration.incrementAndGet()
        if (Looper.myLooper() == Looper.getMainLooper()) {
            removeClipboardSyncListener(getSystemService(ClipboardManager::class.java))
        } else {
            mainHandler.post {
                removeClipboardSyncListener(getSystemService(ClipboardManager::class.java))
            }
        }
    }

    override fun copySelection(cut: Boolean): ClipboardCopyResult {
        if (Looper.myLooper() == Looper.getMainLooper()) {
            return ClipboardCopyResult(
                null,
                "source=accessibility;finish=main_thread_rejected;resultLength=0",
            )
        }

        val result = AtomicReference<ClipboardCopyResult?>()
        val completed = CountDownLatch(1)
        val posted = mainHandler.post {
            requestSelectionCopy(cut) { copyResult ->
                result.set(copyResult)
                completed.countDown()
            }
        }
        if (!posted) {
            return ClipboardCopyResult(
                null,
                "source=accessibility;finish=post_rejected;resultLength=0",
            )
        }
        return if (completed.await(CLIPBOARD_REQUEST_TIMEOUT_MS, TimeUnit.MILLISECONDS)) {
            result.get() ?: ClipboardCopyResult(
                null,
                "source=accessibility;finish=missing_result;resultLength=0",
            )
        } else {
            ClipboardCopyResult(
                null,
                "source=accessibility;finish=outer_timeout;resultLength=0",
            )
        }
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        if (::pointerOverlay.isInitialized) {
            pointerOverlay.onConfigurationChanged()
        }
    }

    override fun onDestroy() {
        if (::pointerOverlay.isInitialized) {
            PointerInputRouter.detach(pointerOverlay)
            pointerOverlay.close()
        }
        AccessibilityClipboardRouter.detach(this)
        stopControlSession()
        ClipboardSyncRouter.detach(this)
        AccessibilityEnterRouter.detach(this)
        AndroidActionRouter.detach(this)
        mainHandler.removeCallbacksAndMessages(null)
        publishStatus()
        super.onDestroy()
    }

    private fun requestSelectionCopy(
        cut: Boolean,
        complete: (ClipboardCopyResult) -> Unit,
    ) {
        val action = if (cut) AccessibilityNodeInfo.ACTION_CUT else AccessibilityNodeInfo.ACTION_COPY
        val roots = interactiveRoots()
        val targets = roots.mapNotNull { findSelectionTarget(it, action) }
        val selectedTarget = targets.firstOrNull { selectedText(it) != null }
        val target = selectedTarget ?: targets.firstOrNull()

        val clipboard = getSystemService(ClipboardManager::class.java)
        val clipboardTimestampBefore = clipboardTimestamp(clipboard)
        var finished = false
        var contextActionClicked = false
        var actionAccepted = false
        var clipboardCallbackCount = 0
        var emptyClipboardReadCount = 0
        var listener: ClipboardManager.OnPrimaryClipChangedListener? = null
        fun finish(text: String?, stage: String) {
            if (finished) return
            finished = true
            listener?.let(clipboard::removePrimaryClipChangedListener)
            complete(
                ClipboardCopyResult(
                    text,
                    buildString {
                        append("source=accessibility")
                        append(";roots=").append(roots.size)
                        append(";selectedTarget=").append(selectedTarget != null)
                        append(";target=").append(target != null)
                        append(";contextClicked=").append(contextActionClicked)
                        append(";actionAccepted=").append(actionAccepted)
                        append(";clipboardCallbacks=").append(clipboardCallbackCount)
                        append(";emptyReads=").append(emptyClipboardReadCount)
                        append(";timestampChanged=")
                            .append(clipboardChanged(clipboard, clipboardTimestampBefore))
                        append(";finish=").append(stage)
                        append(";resultLength=").append(text?.length ?: 0)
                    },
                ),
            )
        }

        fun finishIfClipboardHasText(stage: String): Boolean {
            if (finished) return true
            val text = readClipboardText(clipboard)
            if (text == null) {
                emptyClipboardReadCount++
                return false
            }
            finish(text, stage)
            return true
        }

        val changeListener = ClipboardManager.OnPrimaryClipChangedListener {
            clipboardCallbackCount++
            // Chrome can notify listeners before its new clip is readable. An empty
            // callback is therefore not a completed copy. Let the provider settle,
            // then keep the existing 180 ms and 650 ms checkpoints as bounded retries.
            mainHandler.postDelayed(
                { finishIfClipboardHasText("clipboard_callback_settle") },
                CLIPBOARD_CALLBACK_SETTLE_MS,
            )
        }
        listener = changeListener
        clipboard.addPrimaryClipChangedListener(changeListener)

        // A visible selection toolbar is more specific than an arbitrary selected
        // node elsewhere. Chrome and other WebViews often put this toolbar in a
        // separate interactive window above the article content.
        contextActionClicked = roots.any { clickContextAction(it, cut) }
        actionAccepted = contextActionClicked || target?.performAction(action) == true
        if (!actionAccepted) {
            finish(null, "action_rejected")
            return
        }

        // Never return AccessibilityNodeInfo.selectedText here. Some apps retain a
        // stale selection range even though the actual Copy action writes the correct
        // new text. Wait for Android's clipboard write and return that exact value.
        mainHandler.postDelayed(
            {
                if (clipboardChanged(clipboard, clipboardTimestampBefore)) {
                    finishIfClipboardHasText("timestamp_settle")
                }
            },
            CONTEXT_COPY_SETTLE_MS,
        )
        mainHandler.postDelayed(
            {
                val changed = clipboardChanged(clipboard, clipboardTimestampBefore)
                if (!changed) {
                    finish(null, "clipboard_unchanged")
                } else if (!finishIfClipboardHasText("timestamp_timeout_read")) {
                    finish(null, "clipboard_still_empty")
                }
            },
            CLIPBOARD_CHANGE_TIMEOUT_MS,
        )
    }

    private fun scheduleClipboardSyncRead(
        generation: Int,
        clipboard: ClipboardManager,
    ) {
        if (clipboardSyncSessionGeneration.get() != generation) return
        val eventId = clipboardSyncEventGeneration.incrementAndGet()
        var sampledText: String? = null
        var sampledTimestamp: Long? = null
        var completed = false

        fun stillCurrent(): Boolean =
            !completed &&
                clipboardSyncSessionGeneration.get() == generation &&
                clipboardSyncEventGeneration.get() == eventId

        fun sample() {
            if (!stillCurrent()) return
            sampledText = readClipboardText(clipboard)
            sampledTimestamp = clipboardTimestamp(clipboard)
        }

        fun publishIfStable(stage: String): Boolean {
            if (!stillCurrent()) return false
            val text = readClipboardText(clipboard)
            val timestamp = clipboardTimestamp(clipboard)
            val stable = text != null && text == sampledText && timestamp == sampledTimestamp
            if (!stable) {
                sampledText = text
                sampledTimestamp = timestamp
                return false
            }
            val isFresh = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                timestamp != clipboardSyncBaselineTimestamp
            } else {
                text != clipboardSyncBaselineText
            }
            if (!isFresh) return false
            completed = true
            clipboardSyncBaselineTimestamp = timestamp
            clipboardSyncBaselineText = text
            clipboardSyncState.publish(
                text,
                "source=accessibility;finish=$stage;resultLength=${text.length}",
            )
            return true
        }

        mainHandler.postDelayed(::sample, CLIPBOARD_SYNC_FIRST_SAMPLE_MS)
        mainHandler.postDelayed(
            { publishIfStable("stable_clipboard") },
            CLIPBOARD_SYNC_STABLE_SAMPLE_MS,
        )
        mainHandler.postDelayed(
            {
                if (!publishIfStable("final_stable_clipboard") && stillCurrent()) {
                    completed = true
                    clipboardSyncState.publish(
                        null,
                        "source=accessibility;finish=clipboard_unavailable;resultLength=0",
                    )
                }
            },
            CLIPBOARD_SYNC_FINAL_SAMPLE_MS,
        )
    }

    private fun removeClipboardSyncListener(clipboard: ClipboardManager) {
        clipboardSyncListener?.let(clipboard::removePrimaryClipChangedListener)
        clipboardSyncListener = null
    }

    private fun runOnMainBlocking(action: () -> Unit): Boolean {
        if (Looper.myLooper() == Looper.getMainLooper()) {
            action()
            return true
        }
        val completed = CountDownLatch(1)
        if (!mainHandler.post {
                try {
                    action()
                } finally {
                    completed.countDown()
                }
            }
        ) {
            return false
        }
        return completed.await(CLIPBOARD_SYNC_SETUP_TIMEOUT_MS, TimeUnit.MILLISECONDS)
    }

    private fun findVisibleSendButton(
        root: AccessibilityNodeInfo,
        editorBounds: Rect?,
    ): AccessibilityNodeInfo? {
        val candidates = mutableListOf<Pair<AccessibilityNodeInfo, Rect>>()
        val queue = ArrayDeque<AccessibilityNodeInfo>()
        queue.add(root)
        while (queue.isNotEmpty()) {
            val node = queue.removeFirst()
            val label = node.contentDescription?.toString() ?: node.text?.toString()
            val resourceId = node.viewIdResourceName
            if (
                node.isVisibleToUser &&
                node.isEnabled &&
                (label.isSendLabel() || resourceId.isSendResourceId())
            ) {
                candidates.add(node to Rect().also(node::getBoundsInScreen))
            }
            for (index in 0 until node.childCount) {
                node.getChild(index)?.let(queue::addLast)
            }
        }
        Log.d(LOG_TAG, "enter: Send button candidates=${candidates.size}")
        if (candidates.isEmpty()) return null

        if (editorBounds != null) {
            val editorNodeBounds = editorBounds.asNodeBounds()
            candidates
                .filter { (_, bounds) -> isNearEditorSendPosition(editorNodeBounds, bounds.asNodeBounds()) }
                .minByOrNull { (_, bounds) -> kotlin.math.abs(bounds.asNodeBounds().centerY - editorNodeBounds.centerY) }
                ?.let { return it.first }
        }

        // No confirmed focused editor to anchor against, or nothing matched near it. Fall back
        // to the lowest matching candidate on screen, since a composer's Send control is almost
        // always at the bottom of the visible content.
        return candidates.maxByOrNull { (_, bounds) -> bounds.bottom }?.first
    }

    private fun interactiveRoots(): List<AccessibilityNodeInfo> {
        val roots = mutableListOf<AccessibilityNodeInfo>()
        val windowIds = mutableSetOf<Int>()
        windows.forEach { window ->
            val root = window.root ?: return@forEach
            if (windowIds.add(root.windowId)) roots.add(root)
        }
        rootInActiveWindow?.let { root ->
            if (windowIds.add(root.windowId)) roots.add(root)
        }
        return roots
    }

    private fun findSelectionTarget(
        root: AccessibilityNodeInfo,
        action: Int,
    ): AccessibilityNodeInfo? {
        var actionFallback: AccessibilityNodeInfo? = null
        val queue = ArrayDeque<AccessibilityNodeInfo>()
        queue.add(root)
        while (queue.isNotEmpty()) {
            val node = queue.removeFirst()
            val supportsAction = node.actionList.any { it.id == action }
            if (
                node.isVisibleToUser &&
                selectedText(node) != null &&
                (supportsAction || action == AccessibilityNodeInfo.ACTION_COPY)
            ) {
                return node
            }
            if (node.isVisibleToUser && supportsAction && actionFallback == null) {
                actionFallback = node
            }
            for (index in 0 until node.childCount) {
                node.getChild(index)?.let(queue::addLast)
            }
        }
        return actionFallback
    }

    private fun selectedText(node: AccessibilityNodeInfo): String? {
        val text = node.text?.toString() ?: return null
        val start = node.textSelectionStart
        val end = node.textSelectionEnd
        if (start < 0 || end <= start || end > text.length) return null
        return text.substring(start, end).takeIf(String::isNotEmpty)
    }

    private fun clickContextAction(root: AccessibilityNodeInfo, cut: Boolean): Boolean {
        val expected = if (cut) "cut" else "copy"
        val queue = ArrayDeque<AccessibilityNodeInfo>()
        queue.add(root)
        while (queue.isNotEmpty()) {
            val node = queue.removeFirst()
            val label = node.text?.toString() ?: node.contentDescription?.toString()
            if (
                node.isVisibleToUser &&
                label?.equals(expected, ignoreCase = true) == true &&
                performClick(node)
            ) return true
            for (index in 0 until node.childCount) {
                node.getChild(index)?.let(queue::addLast)
            }
        }
        return false
    }

    private fun performClick(node: AccessibilityNodeInfo): Boolean {
        var candidate: AccessibilityNodeInfo? = node
        repeat(MAX_CLICK_ANCESTORS + 1) {
            val current = candidate ?: return false
            if (
                current.actionList.any { it.id == AccessibilityNodeInfo.ACTION_CLICK } &&
                current.performAction(AccessibilityNodeInfo.ACTION_CLICK)
            ) return true
            candidate = current.parent
        }
        return false
    }

    private fun readClipboardText(clipboard: ClipboardManager): String? {
        val clip = clipboard.primaryClip ?: return null
        if (clip.itemCount == 0) return null
        return clip.getItemAt(0).coerceToText(this)?.toString()?.takeIf(String::isNotEmpty)
    }

    private fun clipboardTimestamp(clipboard: ClipboardManager): Long? =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            clipboard.primaryClipDescription?.timestamp
        } else {
            null
        }

    private fun clipboardChanged(clipboard: ClipboardManager, timestampBefore: Long?): Boolean =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            clipboard.primaryClipDescription?.timestamp != timestampBefore
        } else {
            false
        }

    private fun publishStatus() {
        sendBroadcast(
            Intent(ACTION_ACCESSIBILITY_STATUS_CHANGED)
                .setPackage(packageName),
        )
    }

    companion object {
        private const val APP_SEARCH_PACKAGE = "net.pnhdroid.appsearch"
        private const val PREVIOUS_APP_SECOND_PRESS_MS = 250L
        private const val LOG_TAG = "FoldBridge"
        private const val CONTEXT_COPY_SETTLE_MS = 180L
        private const val CLIPBOARD_CALLBACK_SETTLE_MS = 60L
        private const val CLIPBOARD_CHANGE_TIMEOUT_MS = 650L
        private const val CLIPBOARD_REQUEST_TIMEOUT_MS = 1_000L
        private const val CLIPBOARD_SYNC_FIRST_SAMPLE_MS = 60L
        private const val CLIPBOARD_SYNC_STABLE_SAMPLE_MS = 180L
        private const val CLIPBOARD_SYNC_FINAL_SAMPLE_MS = 650L
        private const val CLIPBOARD_SYNC_SETUP_TIMEOUT_MS = 500L
        private const val MAX_CLICK_ANCESTORS = 3
        const val ACTION_ACCESSIBILITY_STATUS_CHANGED =
            "com.rohitvarma.foldbridge.action.ACCESSIBILITY_STATUS_CHANGED"

        fun isEnabled(context: Context): Boolean {
            val expected = ComponentName(context, FoldBridgeAccessibilityService::class.java)
            val manager = context.getSystemService(AccessibilityManager::class.java)
            return manager
                .getEnabledAccessibilityServiceList(AccessibilityServiceInfo.FEEDBACK_ALL_MASK)
                .any { service ->
                    val info = service.resolveInfo.serviceInfo
                    ComponentName(info.packageName, info.name) == expected
                }
        }
    }
}

private val sendWordPattern = Regex("\\bsend\\b", RegexOption.IGNORE_CASE)
private val submitWordPattern = Regex("\\bsubmit\\b", RegexOption.IGNORE_CASE)
private val composerIntentWordPattern = Regex("\\b(message|prompt|reply)\\b", RegexOption.IGNORE_CASE)
private val camelCaseBoundaryPattern = Regex("(?<=[a-z0-9])(?=[A-Z])")
private val resourceIdSeparatorPattern = Regex("[^A-Za-z0-9]+")

// Composer UIs phrase their accessible Send label differently ("Send", "Send message",
// "Send message to Claude", "Submit prompt", ...). Accept those composer-specific
// variants without treating an unrelated nearby action such as "Send gift" as the
// editor's primary action.
internal fun String?.isSendLabel(): Boolean {
    val normalized = this?.trim() ?: return false
    if (normalized.isEmpty()) return false
    if (normalized.equals("send", ignoreCase = true) || normalized.equals("submit", ignoreCase = true)) {
        return true
    }
    val hasSendAction = sendWordPattern.containsMatchIn(normalized) ||
        submitWordPattern.containsMatchIn(normalized)
    return hasSendAction && composerIntentWordPattern.containsMatchIn(normalized)
}

// Icon-only Send buttons often carry no visible text/contentDescription at all; the
// composer still tags them with a "send"/"submit" resource id. Tokenize snake_case,
// kebab-case, and camelCase ids so "resend" or "sender" cannot become false positives.
internal fun String?.isSendResourceId(): Boolean {
    if (this.isNullOrEmpty()) return false
    val resourceName = substringAfterLast('/')
    val tokenized = camelCaseBoundaryPattern.replace(resourceName, " ")
    return tokenized
        .split(resourceIdSeparatorPattern)
        .any { token ->
            token.equals("send", ignoreCase = true) || token.equals("submit", ignoreCase = true)
        }
}

internal data class NodeBounds(
    val left: Int,
    val top: Int,
    val right: Int,
    val bottom: Int,
) {
    val width: Int get() = right - left
    val height: Int get() = bottom - top
    val centerX: Int get() = (left + right) / 2
    val centerY: Int get() = (top + bottom) / 2
    val isEmpty: Boolean get() = width <= 0 || height <= 0
}

private fun Rect.asNodeBounds() = NodeBounds(left, top, right, bottom)

internal fun isNearEditorSendPosition(editor: NodeBounds, candidate: NodeBounds): Boolean {
    if (editor.isEmpty || candidate.isEmpty) return false
    val verticalMargin = maxOf(editor.height, candidate.height)
    val verticallyNear = candidate.centerY in
        (editor.top - verticalMargin)..(editor.bottom + verticalMargin)
    return verticallyNear && candidate.centerX >= editor.centerX
}
