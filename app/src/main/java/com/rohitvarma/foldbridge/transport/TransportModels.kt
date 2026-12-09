package com.rohitvarma.foldbridge.transport

data class DisplayGeometry(
    val width: Int,
    val height: Int,
)

enum class PointerEdge(val wireName: String) {
    LEFT("left"), RIGHT("right"), TOP("top"), BOTTOM("bottom"),
    ;

    companion object {
        fun fromWireName(value: String): PointerEdge? =
            entries.firstOrNull { it.wireName == value }
    }
}

data class EdgeDestination(
    val edge: PointerEdge,
    val label: String,
)

enum class MouseButton(val wireName: String) {
    LEFT("left"),
    RIGHT("right"),
    MIDDLE("middle"),
    ;

    companion object {
        fun fromWireName(value: String): MouseButton? = entries.firstOrNull { it.wireName == value }
    }
}

enum class KeyboardCommand(val wireName: String) {
    BACKSPACE("backspace"), ENTER("enter"), NEWLINE("newline"), TAB("tab"),
    ESCAPE("escape"), DELETE("delete"),
    ARROW_LEFT("arrow_left"), ARROW_RIGHT("arrow_right"),
    ARROW_UP("arrow_up"), ARROW_DOWN("arrow_down"),
    HOME("home"), END("end"), PAGE_UP("page_up"), PAGE_DOWN("page_down"),
    COPY("copy"), CUT("cut"), PASTE("paste"), SELECT_ALL("select_all"),
    ;

    companion object {
        fun fromWireName(value: String): KeyboardCommand? =
            entries.firstOrNull { it.wireName == value }
    }
}

enum class AndroidAction(val wireName: String) {
    BACK("back"), HOME("home"), RECENTS("recents"), APP_SEARCH("app_search"),

    /** Sent only by desktops that saw [ProtocolCodec.FEATURE_TRACKPAD_ACTIONS] in hello_ack. */
    NOTIFICATIONS("notifications"), PREVIOUS_APP("previous_app"),
    ;

    companion object {
        fun fromWireName(value: String): AndroidAction? =
            entries.firstOrNull { it.wireName == value }
    }
}

enum class TouchScrollPhase(val wireName: String) {
    BEGIN("begin"), MOVE("move"), END("end");

    companion object {
        fun fromWireName(value: String?): TouchScrollPhase? = entries.firstOrNull { it.wireName == value }
    }
}

enum class TransportState {
    STOPPED,
    STARTING,
    LISTENING,
    CONNECTED,
    ERROR,
}

data class TransportSnapshot(
    val state: TransportState,
    val detail: String,
    val clientAddress: String? = null,
    val sessionId: String? = null,
)

data class ClipboardCopyResult(
    val text: String?,
    val diagnostic: String,
)

data class ClipboardPasteResult(
    val accepted: Boolean,
    val diagnostic: String,
)

data class ClipboardSyncResult(
    val active: Boolean,
    val sequence: Long,
    val text: String?,
    val diagnostic: String,
)

data class PointerReadyResult(
    val ready: Boolean,
    val diagnostic: String,
)

fun interface TransportObserver {
    fun onSnapshot(snapshot: TransportSnapshot)
}

interface PointerInput {
    fun onSessionStarted() = Unit

    fun moveBy(dx: Int, dy: Int)

    fun buttonDown(button: MouseButton) = Unit

    fun buttonUp(button: MouseButton) = Unit

    fun scrollBy(delta: Int) = Unit

    /** A trackpad scroll held as one finger-like touch; [dyDp] > 0 moves the finger down. */
    fun touchScroll(phase: TouchScrollPhase, dyDp: Double) = Unit

    fun swipeHorizontally(direction: Int) = Unit

    fun enterAt(edge: PointerEdge, normalizedPosition: Double): PointerReadyResult =
        PointerReadyResult(false, "source=pointer;finish=no_handler")

    fun enterAt(
        edge: PointerEdge,
        normalizedPosition: Double,
        destinations: List<EdgeDestination>,
    ): PointerReadyResult = enterAt(edge, normalizedPosition)

    fun exit() = Unit

    fun onSessionEnded() = Unit

    companion object {
        val NONE = object : PointerInput {
            override fun moveBy(dx: Int, dy: Int) = Unit
        }
    }
}

interface KeyboardInput {
    fun onSessionStarted() = Unit

    /** The desktop now owns control; only then may the FoldBridge keyboard stay selected. */
    fun onControlEntered() = Unit
    fun onControlExited() = Unit
    fun commitText(text: String)
    fun pasteText(text: String): ClipboardPasteResult =
        ClipboardPasteResult(false, "source=none;finish=no_handler;inputLength=${text.length}")
    fun command(command: KeyboardCommand)
    fun copySelection(cut: Boolean): ClipboardCopyResult =
        ClipboardCopyResult(null, "source=none;finish=no_handler;resultLength=0")
    fun onSessionEnded() = Unit

    companion object {
        val NONE = object : KeyboardInput {
            override fun commitText(text: String) = Unit
            override fun command(command: KeyboardCommand) = Unit
        }
    }
}

interface ClipboardSyncInput {
    fun startControlSession()

    fun poll(afterSequence: Long): ClipboardSyncResult

    fun stopControlSession()

    companion object {
        val NONE = object : ClipboardSyncInput {
            override fun startControlSession() = Unit

            override fun poll(afterSequence: Long) = ClipboardSyncResult(
                active = false,
                sequence = 0,
                text = null,
                diagnostic = "source=none;finish=no_handler;resultLength=0",
            )

            override fun stopControlSession() = Unit
        }
    }
}

fun interface AndroidActionInput {
    fun perform(action: AndroidAction)

    companion object {
        val NONE = AndroidActionInput { }
    }
}
