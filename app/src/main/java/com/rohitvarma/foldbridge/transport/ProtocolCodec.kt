package com.rohitvarma.foldbridge.transport

import com.google.gson.Gson
import com.google.gson.JsonObject
import com.google.gson.JsonParser

internal sealed interface IncomingMessage {
    data class Hello(
        val version: Int,
        val appVersion: String,
        val sessionId: String?,
        /** Optional capabilities the desktop understands, such as [ProtocolCodec.FEATURE_DISPLAY_GEOMETRY]. */
        val features: Set<String> = emptySet(),
    ) : IncomingMessage
    data class Ping(val timestampMs: Long) : IncomingMessage
    data class ControlEnter(
        val edge: PointerEdge,
        val normalizedPosition: Double,
        val destinations: List<EdgeDestination> = emptyList(),
    ) : IncomingMessage
    data object ControlExit : IncomingMessage
    data class MouseMove(val dx: Int, val dy: Int) : IncomingMessage
    data class MouseDown(val button: MouseButton) : IncomingMessage
    data class MouseUp(val button: MouseButton) : IncomingMessage
    data class MouseWheel(val delta: Int, val horizontalSwipe: Int = 0) : IncomingMessage
    data class TouchScroll(val phase: TouchScrollPhase, val dyDp: Double) : IncomingMessage
    data class TextInput(val text: String) : IncomingMessage
    data class KeyCommand(val command: KeyboardCommand) : IncomingMessage
    data class ClipboardPaste(
        val requestId: String,
        val text: String,
    ) : IncomingMessage
    data class ClipboardRead(
        val requestId: String,
        val cut: Boolean,
    ) : IncomingMessage
    data class ClipboardPoll(
        val requestId: String,
        val afterSequence: Long,
    ) : IncomingMessage
    data class AndroidActionMessage(val action: AndroidAction) : IncomingMessage
    data class Unknown(val type: String) : IncomingMessage
}

internal class ProtocolException(message: String) : Exception(message)

internal object ProtocolCodec {
    const val VERSION = 2
    const val APP_VERSION = "0.10.25-dev"
    const val MAX_LINE_CHARS = 524_288
    const val FEATURE_DISPLAY_GEOMETRY = "display_geometry"

    /** Phone-side capability: understands the notifications and previous_app actions. */
    const val FEATURE_TRACKPAD_ACTIONS = "trackpad_actions"

    /** Phone-side capability: understands touch_scroll (trackpad scrolling as one touch). */
    const val FEATURE_TOUCH_SCROLL = "touch_scroll"
    private const val MAX_TOUCH_SCROLL_DP = 10_000.0
    private const val MAX_FEATURES = 16
    private const val MAX_FEATURE_CHARS = 32
    const val MAX_CLIPBOARD_CHARS = 65_536
    private const val MAX_TEXT_CHARS = 256
    private const val MAX_DESTINATION_LABEL_CHARS = 24
    private const val MAX_REQUEST_ID_CHARS = 64
    private const val MAX_DIAGNOSTIC_CHARS = 1_024

    private val gson = Gson()

    fun decode(line: String): IncomingMessage {
        decodeMouseMoveFast(line)?.let { return it }
        val json = try {
            JsonParser.parseString(line).asJsonObject
        } catch (error: Exception) {
            throw ProtocolException("Invalid JSON: ${error.message ?: "unknown parse error"}")
        }

        val type = json.stringValue("type")
            ?: throw ProtocolException("Message is missing a string 'type' field")

        return when (type) {
            "hello" -> IncomingMessage.Hello(
                version = json.intValue("version")
                    ?: throw ProtocolException("hello is missing an integer 'version' field"),
                appVersion = json.stringValue("appVersion")
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_REQUEST_ID_CHARS }
                    ?: throw ProtocolException("hello requires a bounded appVersion"),
                sessionId = json.stringValue("sessionId"),
                features = json.stringSet("features"),
            )

            "ping" -> IncomingMessage.Ping(
                timestampMs = json.longValue("timestampMs")
                    ?: throw ProtocolException("ping is missing an integer 'timestampMs' field"),
            )

            "control_enter" -> {
                val edge = if (json.has("edge")) {
                    json.stringValue("edge")
                        ?.let(PointerEdge::fromWireName)
                        ?: throw ProtocolException(
                            "control_enter edge must be left, right, top, or bottom",
                        )
                } else {
                    PointerEdge.LEFT
                }
                val normalizedPosition = (
                    json.doubleValue("normalizedPosition")
                        ?: json.doubleValue("normalizedY")
                    )
                    ?.takeIf { it.isFinite() && it in 0.0..1.0 }
                    ?: throw ProtocolException(
                        "control_enter requires a normalized position between 0 and 1",
                    )
                IncomingMessage.ControlEnter(
                    edge,
                    normalizedPosition,
                    json.edgeDestinations(),
                )
            }

            "control_exit" -> IncomingMessage.ControlExit

            "mouse_move" -> IncomingMessage.MouseMove(
                dx = json.intValue("dx")
                    ?: throw ProtocolException("mouse_move is missing an integer 'dx' field"),
                dy = json.intValue("dy")
                    ?: throw ProtocolException("mouse_move is missing an integer 'dy' field"),
            )

            "mouse_down" -> IncomingMessage.MouseDown(
                button = json.mouseButton("button")
                    ?: throw ProtocolException("mouse_down has an unsupported 'button' field"),
            )

            "mouse_up" -> IncomingMessage.MouseUp(
                button = json.mouseButton("button")
                    ?: throw ProtocolException("mouse_up has an unsupported 'button' field"),
            )

            "mouse_wheel" -> IncomingMessage.MouseWheel(
                delta = json.intValue("delta")
                    ?: throw ProtocolException("mouse_wheel is missing an integer 'delta' field"),
                horizontalSwipe = if (json.has("horizontalSwipe")) {
                    json.intValue("horizontalSwipe")?.takeIf { it in -1..1 }
                        ?: throw ProtocolException("mouse_wheel horizontalSwipe must be -1, 0 or 1")
                } else 0,
            )

            "touch_scroll" -> IncomingMessage.TouchScroll(
                phase = TouchScrollPhase.fromWireName(json.stringValue("phase"))
                    ?: throw ProtocolException("touch_scroll has an unsupported 'phase' field"),
                dyDp = if (json.has("dy")) {
                    json.doubleValue("dy")?.takeIf { it.isFinite() && kotlin.math.abs(it) <= MAX_TOUCH_SCROLL_DP }
                        ?: throw ProtocolException("touch_scroll dy must be a bounded number")
                } else 0.0,
            )

            "text_input" -> IncomingMessage.TextInput(
                text = json.stringValue("text")
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_TEXT_CHARS }
                    ?: throw ProtocolException("text_input requires bounded non-empty text"),
            )

            "key_command" -> IncomingMessage.KeyCommand(
                command = json.stringValue("command")
                    ?.let(KeyboardCommand::fromWireName)
                    ?: throw ProtocolException("key_command has an unsupported 'command' field"),
            )

            "clipboard_paste" -> IncomingMessage.ClipboardPaste(
                requestId = json.stringValue("requestId")
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_REQUEST_ID_CHARS }
                    ?: throw ProtocolException("clipboard_paste requires a bounded requestId"),
                text = json.stringValue("text")
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_CLIPBOARD_CHARS }
                    ?: throw ProtocolException("clipboard_paste requires bounded non-empty text"),
            )

            "clipboard_read" -> IncomingMessage.ClipboardRead(
                requestId = json.stringValue("requestId")
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_REQUEST_ID_CHARS }
                    ?: throw ProtocolException("clipboard_read requires a bounded requestId"),
                cut = when (json.stringValue("operation")) {
                    "copy" -> false
                    "cut" -> true
                    else -> throw ProtocolException("clipboard_read operation must be copy or cut")
                },
            )

            "clipboard_poll" -> IncomingMessage.ClipboardPoll(
                requestId = json.stringValue("requestId")
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_REQUEST_ID_CHARS }
                    ?: throw ProtocolException("clipboard_poll requires a bounded requestId"),
                afterSequence = json.longValue("afterSequence")
                    ?.takeIf { it >= 0 }
                    ?: throw ProtocolException(
                        "clipboard_poll requires a non-negative afterSequence",
                    ),
            )

            "android_action" -> IncomingMessage.AndroidActionMessage(
                action = json.stringValue("action")
                    ?.let(AndroidAction::fromWireName)
                    ?: throw ProtocolException("android_action has an unsupported 'action' field"),
            )

            else -> IncomingMessage.Unknown(type)
        }
    }

    fun helloAck(geometry: DisplayGeometry): String = encode(
        mapOf(
            "type" to "hello_ack",
            "version" to VERSION,
            "appVersion" to APP_VERSION,
            "displayWidth" to geometry.width,
            "displayHeight" to geometry.height,
            "features" to listOf(FEATURE_TRACKPAD_ACTIONS, FEATURE_TOUCH_SCROLL),
        ),
    )

    /** Sent only to desktops that announced [FEATURE_DISPLAY_GEOMETRY]; older ones read replies in order. */
    fun displayGeometry(geometry: DisplayGeometry): String = encode(
        mapOf(
            "type" to "display_geometry",
            "displayWidth" to geometry.width,
            "displayHeight" to geometry.height,
        ),
    )

    fun pong(timestampMs: Long): String = encode(
        mapOf(
            "type" to "pong",
            "timestampMs" to timestampMs,
        ),
    )

    fun controlEnterAck(result: PointerReadyResult): String = encode(
        mapOf(
            "type" to "control_enter_ack",
            "ready" to result.ready,
            "diagnostic" to result.diagnostic.take(MAX_DIAGNOSTIC_CHARS),
        ),
    )

    fun error(code: String, message: String): String = encode(
        mapOf(
            "type" to "error",
            "code" to code,
            "message" to message,
        ),
    )

    fun clipboardText(requestId: String, result: ClipboardCopyResult): String = encode(
        mapOf(
            "type" to "clipboard_text",
            "requestId" to requestId,
            "text" to result.text?.boundedClipboardText(),
            "diagnostic" to result.diagnostic.take(MAX_DIAGNOSTIC_CHARS),
        ),
    )

    fun clipboardPasteAck(requestId: String, result: ClipboardPasteResult): String = encode(
        mapOf(
            "type" to "clipboard_paste_ack",
            "requestId" to requestId,
            "accepted" to result.accepted,
            "diagnostic" to result.diagnostic.take(MAX_DIAGNOSTIC_CHARS),
        ),
    )

    fun clipboardSync(requestId: String, result: ClipboardSyncResult): String = encode(
        mapOf(
            "type" to "clipboard_sync",
            "requestId" to requestId,
            "active" to result.active,
            "sequence" to result.sequence,
            "text" to result.text?.boundedClipboardText(),
            "diagnostic" to result.diagnostic.take(MAX_DIAGNOSTIC_CHARS),
        ),
    )

    private fun encode(value: Any): String = gson.toJson(value)

    private fun JsonObject.stringValue(name: String): String? =
        get(name)?.takeUnless { it.isJsonNull }?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isString }?.asString

    /**
     * `mouse_move` is by far the most frequent message: one per mouse report, up to 1000 a
     * second. Windows always writes it as `{"type":"mouse_move","dx":N,"dy":N}`, so that exact
     * shape is read without building a JSON tree. Any other shape takes the general parser.
     */
    internal fun decodeMouseMoveFast(line: String): IncomingMessage.MouseMove? {
        if (!line.startsWith(MOVE_PREFIX) || !line.endsWith('}')) return null
        val dxEnd = line.indexOf(',', MOVE_PREFIX.length)
        if (dxEnd < 0 || !line.startsWith(MOVE_DY_FIELD, dxEnd)) return null
        val dx = parseSmallInt(line, MOVE_PREFIX.length, dxEnd) ?: return null
        val dy = parseSmallInt(line, dxEnd + MOVE_DY_FIELD.length, line.length - 1) ?: return null
        return IncomingMessage.MouseMove(dx, dy)
    }

    /** Parses a plain JSON integer of at most nine digits in `text[start, end)`. */
    private fun parseSmallInt(text: String, start: Int, end: Int): Int? {
        var index = start
        val negative = index < end && text[index] == '-'
        if (negative) index++
        val digits = end - index
        if (digits !in 1..9 || (digits > 1 && text[index] == '0')) return null
        var value = 0
        while (index < end) {
            val digit = text[index] - '0'
            if (digit !in 0..9) return null
            value = value * 10 + digit
            index++
        }
        return if (negative) -value else value
    }

    private const val MOVE_PREFIX = "{\"type\":\"mouse_move\",\"dx\":"
    private const val MOVE_DY_FIELD = ",\"dy\":"

    private fun JsonObject.stringSet(name: String): Set<String> = try {
        get(name)?.takeIf { it.isJsonArray }?.asJsonArray
            ?.take(MAX_FEATURES)
            ?.mapNotNull { element ->
                element.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isString }?.asString
                    ?.takeIf { it.isNotEmpty() && it.length <= MAX_FEATURE_CHARS }
            }
            ?.toSet()
            .orEmpty()
    } catch (_: Exception) {
        emptySet()
    }

    private fun JsonObject.intValue(name: String): Int? = try {
        get(name)?.takeUnless { it.isJsonNull }?.asInt
    } catch (_: Exception) {
        null
    }

    private fun JsonObject.longValue(name: String): Long? = try {
        get(name)?.takeUnless { it.isJsonNull }?.asLong
    } catch (_: Exception) {
        null
    }

    private fun JsonObject.doubleValue(name: String): Double? = try {
        get(name)?.takeUnless { it.isJsonNull }?.asDouble
    } catch (_: Exception) {
        null
    }

    private fun JsonObject.edgeDestinations(): List<EdgeDestination> {
        val value = get("destinations") ?: return emptyList()
        if (!value.isJsonArray || value.asJsonArray.size() > PointerEdge.entries.size) {
            throw ProtocolException("control_enter destinations must be a bounded array")
        }
        val destinations = value.asJsonArray.map { element ->
            if (!element.isJsonObject) {
                throw ProtocolException("control_enter destination must be an object")
            }
            val destination = element.asJsonObject
            val edge = destination.stringValue("edge")
                ?.let(PointerEdge::fromWireName)
                ?: throw ProtocolException("control_enter destination has an unsupported edge")
            val label = destination.stringValue("label")
                ?.trim()
                ?.takeIf { it.isNotEmpty() && it.length <= MAX_DESTINATION_LABEL_CHARS }
                ?: throw ProtocolException("control_enter destination requires a bounded label")
            EdgeDestination(edge, label)
        }
        if (destinations.map(EdgeDestination::edge).distinct().size != destinations.size) {
            throw ProtocolException("control_enter destinations must use unique edges")
        }
        return destinations
    }

    private fun JsonObject.mouseButton(name: String): MouseButton? =
        stringValue(name)?.let(MouseButton::fromWireName)

}
