package com.rohitvarma.foldbridge.transport

import com.google.gson.JsonParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolCodecTest {
    @Test
    fun decodesHello() {
        assertEquals(
            IncomingMessage.Hello(
                version = 2,
                appVersion = "0.10.25-dev",
                sessionId = "session-123",
            ),
            ProtocolCodec.decode(
                """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"session-123"}""",
            ),
        )
    }

    @Test
    fun rejectsHelloWithoutVersion() {
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"hello"}""")
        }
    }

    @Test
    fun rejectsHelloWithoutMatchingBuildIdentity() {
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"hello","version":2}""")
        }
    }

    @Test
    fun decodesRelativeMouseMovement() {
        assertEquals(
            IncomingMessage.MouseMove(dx = 15, dy = -2),
            ProtocolCodec.decode("""{"type":"mouse_move","dx":15,"dy":-2}"""),
        )
    }

    @Test
    fun ignoresWindowsKeepAlives() {
        // Windows keeps a sleepy wireless link awake with this one-way message.
        assertEquals(
            IncomingMessage.Unknown("keepalive"),
            ProtocolCodec.decode("""{"type":"keepalive"}"""),
        )
    }

    @Test
    fun fastMovementPathMatchesTheGeneralParser() {
        for ((dx, dy) in listOf(0 to 0, 15 to -2, -1 to 1, 999_999_999 to -999_999_999, -40 to 7)) {
            val line = """{"type":"mouse_move","dx":$dx,"dy":$dy}"""
            assertEquals(IncomingMessage.MouseMove(dx, dy), ProtocolCodec.decodeMouseMoveFast(line))
            assertEquals(IncomingMessage.MouseMove(dx, dy), ProtocolCodec.decode(line))
        }
    }

    @Test
    fun otherMovementShapesUseTheGeneralParser() {
        for (line in listOf(
            """{"dx":3,"dy":4,"type":"mouse_move"}""",
            """{"type":"mouse_move","dx":3,"dy":4,"extra":true}""",
            """{"type":"mouse_move", "dx":3, "dy":4}""",
            """{"type":"mouse_move","dx":3.0,"dy":4}""",
            """{"type":"mouse_move","dx":1234567890,"dy":4}""",
            """{"type":"mouse_move","dx":03,"dy":4}""",
            """{"type":"mouse_move","dx":-,"dy":4}""",
        )) {
            assertEquals(line, null, ProtocolCodec.decodeMouseMoveFast(line))
        }
        assertEquals(
            IncomingMessage.MouseMove(dx = 3, dy = 4),
            ProtocolCodec.decode("""{"dx":3,"dy":4,"type":"mouse_move"}"""),
        )
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"mouse_move","dx":-,"dy":4}""")
        }
    }

    @Test
    fun decodesControlBoundaryMessages() {
        assertEquals(
            IncomingMessage.ControlEnter(
                edge = PointerEdge.LEFT,
                normalizedPosition = 0.375,
            ),
            ProtocolCodec.decode("""{"type":"control_enter","normalizedY":0.375}"""),
        )
        assertEquals(
            IncomingMessage.ControlEnter(
                edge = PointerEdge.BOTTOM,
                normalizedPosition = 0.625,
                destinations = listOf(
                    EdgeDestination(PointerEdge.LEFT, "Laptop"),
                    EdgeDestination(PointerEdge.RIGHT, "Monitor"),
                ),
            ),
            ProtocolCodec.decode(
                """{"type":"control_enter","edge":"bottom","normalizedPosition":0.625,"destinations":[{"edge":"left","label":"Laptop"},{"edge":"right","label":"Monitor"}]}""",
            ),
        )
        assertEquals(
            IncomingMessage.ControlExit,
            ProtocolCodec.decode("""{"type":"control_exit"}"""),
        )
    }

    @Test
    fun rejectsControlEntryOutsideDisplayRange() {
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"control_enter","normalizedY":1.01}""")
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode(
                """{"type":"control_enter","edge":"diagonal","normalizedPosition":0.5}""",
            )
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode(
                """{"type":"control_enter","edge":"left","normalizedPosition":0.5,"destinations":[{"edge":"left","label":"Laptop"},{"edge":"left","label":"Duplicate"}]}""",
            )
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode(
                """{"type":"control_enter","edge":"left","normalizedPosition":0.5,"destinations":[{"edge":"right","label":""}]}""",
            )
        }
    }

    @Test
    fun decodesMouseButtonsAndWheel() {
        assertEquals(
            IncomingMessage.MouseDown(MouseButton.LEFT),
            ProtocolCodec.decode("""{"type":"mouse_down","button":"left"}"""),
        )
        assertEquals(
            IncomingMessage.MouseUp(MouseButton.RIGHT),
            ProtocolCodec.decode("""{"type":"mouse_up","button":"right"}"""),
        )
        assertEquals(
            IncomingMessage.MouseWheel(delta = -120),
            ProtocolCodec.decode("""{"type":"mouse_wheel","delta":-120}"""),
        )
    }

    @Test
    fun rejectsUnsupportedMouseButton() {
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"mouse_down","button":"side-seven"}""")
        }
    }

    @Test
    fun decodesHorizontalSwipeWithoutChangingLegacyVerticalWheel() {
        for (direction in listOf(-1, 0, 1)) {
            assertEquals(IncomingMessage.MouseWheel(0, direction), ProtocolCodec.decode(
                """{"type":"mouse_wheel","delta":0,"horizontalSwipe":$direction}""",
            ))
        }
        assertEquals(IncomingMessage.MouseWheel(-120), ProtocolCodec.decode("""{"type":"mouse_wheel","delta":-120}"""))
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"mouse_wheel","delta":0,"horizontalSwipe":2}""")
        }
    }

    @Test
    fun decodesKeyboardTextAndCommands() {
        assertEquals(
            IncomingMessage.TextInput("Fold"),
            ProtocolCodec.decode("""{"type":"text_input","text":"Fold"}"""),
        )
        assertEquals(
            IncomingMessage.KeyCommand(KeyboardCommand.BACKSPACE),
            ProtocolCodec.decode(
                """{"type":"key_command","command":"backspace"}""",
            ),
        )
        assertEquals(
            IncomingMessage.KeyCommand(KeyboardCommand.ESCAPE),
            ProtocolCodec.decode("""{"type":"key_command","command":"escape"}"""),
        )
        assertEquals(
            IncomingMessage.KeyCommand(KeyboardCommand.NEWLINE),
            ProtocolCodec.decode("""{"type":"key_command","command":"newline"}"""),
        )
        assertEquals(
            IncomingMessage.AndroidActionMessage(AndroidAction.RECENTS),
            ProtocolCodec.decode(
                """{"type":"android_action","action":"recents"}""",
            ),
        )
        assertEquals(
            IncomingMessage.AndroidActionMessage(AndroidAction.APP_SEARCH),
            ProtocolCodec.decode(
                """{"type":"android_action","action":"app_search"}""",
            ),
        )
    }

    @Test
    fun rejectsUnsafeKeyboardPayloads() {
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"text_input","text":""}""")
        }
        val oversized = "x".repeat(257)
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"text_input","text":"$oversized"}""")
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"key_command","command":"launch_missiles"}""")
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"android_action","action":"factory_reset"}""")
        }
    }

    @Test
    fun decodesBoundedClipboardMessages() {
        assertEquals(
            IncomingMessage.ClipboardPaste("paste-1", "Windows clipboard"),
            ProtocolCodec.decode(
                """{"type":"clipboard_paste","requestId":"paste-1","text":"Windows clipboard"}""",
            ),
        )
        assertEquals(
            IncomingMessage.ClipboardRead("request-1", cut = false),
            ProtocolCodec.decode(
                """{"type":"clipboard_read","requestId":"request-1","operation":"copy"}""",
            ),
        )
        assertEquals(
            IncomingMessage.ClipboardRead("request-2", cut = true),
            ProtocolCodec.decode(
                """{"type":"clipboard_read","requestId":"request-2","operation":"cut"}""",
            ),
        )
        assertEquals(
            IncomingMessage.ClipboardPoll("poll-1", afterSequence = 7),
            ProtocolCodec.decode(
                """{"type":"clipboard_poll","requestId":"poll-1","afterSequence":7}""",
            ),
        )
    }

    @Test
    fun rejectsUnsafeClipboardPayloads() {
        val oversized = "x".repeat(ProtocolCodec.MAX_CLIPBOARD_CHARS + 1)
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode(
                """{"type":"clipboard_paste","requestId":"paste-2","text":"$oversized"}""",
            )
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode(
                """{"type":"clipboard_poll","requestId":"poll-2","afterSequence":-1}""",
            )
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode(
                """{"type":"clipboard_read","requestId":"request-3","operation":"watch"}""",
            )
        }
    }

    @Test
    fun helloAckIncludesDisplayGeometry() {
        val response = JsonParser.parseString(
            ProtocolCodec.helloAck(DisplayGeometry(width = 2184, height = 1968)),
        ).asJsonObject

        assertEquals("hello_ack", response["type"].asString)
        assertEquals(2, response["version"].asInt)
        assertEquals("0.10.25-dev", response["appVersion"].asString)
        assertEquals(2184, response["displayWidth"].asInt)
        assertEquals(1968, response["displayHeight"].asInt)
        assertEquals(
            listOf(ProtocolCodec.FEATURE_TRACKPAD_ACTIONS, ProtocolCodec.FEATURE_TOUCH_SCROLL),
            response["features"].asJsonArray.map { it.asString },
        )
    }

    @Test
    fun decodesTouchScroll() {
        assertEquals(
            IncomingMessage.TouchScroll(TouchScrollPhase.BEGIN, 0.0),
            ProtocolCodec.decode("""{"type":"touch_scroll","phase":"begin"}"""),
        )
        assertEquals(
            IncomingMessage.TouchScroll(TouchScrollPhase.MOVE, -12.5),
            ProtocolCodec.decode("""{"type":"touch_scroll","phase":"move","dy":-12.5}"""),
        )
        assertEquals(
            IncomingMessage.TouchScroll(TouchScrollPhase.END, 0.0),
            ProtocolCodec.decode("""{"type":"touch_scroll","phase":"end"}"""),
        )
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"touch_scroll","phase":"fling"}""")
        }
        assertThrows(ProtocolException::class.java) {
            ProtocolCodec.decode("""{"type":"touch_scroll","phase":"move","dy":1e9}""")
        }
    }

    @Test
    fun decodesTrackpadActions() {
        assertEquals(
            IncomingMessage.AndroidActionMessage(AndroidAction.NOTIFICATIONS),
            ProtocolCodec.decode("""{"type":"android_action","action":"notifications"}"""),
        )
        assertEquals(
            IncomingMessage.AndroidActionMessage(AndroidAction.PREVIOUS_APP),
            ProtocolCodec.decode("""{"type":"android_action","action":"previous_app"}"""),
        )
    }

    @Test
    fun controlEntryAckReportsOnlyPointerReadinessAndDiagnostic() {
        val response = JsonParser.parseString(
            ProtocolCodec.controlEnterAck(
                PointerReadyResult(
                    ready = false,
                    diagnostic = "source=router;finish=no_pointer_service",
                ),
            ),
        ).asJsonObject

        assertEquals("control_enter_ack", response["type"].asString)
        assertTrue(!response["ready"].asBoolean)
        assertEquals(
            "source=router;finish=no_pointer_service",
            response["diagnostic"].asString,
        )
    }

    @Test
    fun clipboardResponseAllowsUnavailableSelectionWithoutLeakingOtherData() {
        val response = JsonParser.parseString(
            ProtocolCodec.clipboardText(
                "request-4",
                ClipboardCopyResult(
                    null,
                    "source=test;finish=unavailable;resultLength=0",
                ),
            ),
        ).asJsonObject

        assertEquals("clipboard_text", response["type"].asString)
        assertEquals("request-4", response["requestId"].asString)
        assertTrue(!response.has("text") || response["text"].isJsonNull)
        assertEquals(
            "source=test;finish=unavailable;resultLength=0",
            response["diagnostic"].asString,
        )
    }

    @Test
    fun clipboardResponseDoesNotSplitEmojiAtItsCharacterLimit() {
        val text = "x".repeat(ProtocolCodec.MAX_CLIPBOARD_CHARS - 1) + "😀tail"
        val response = JsonParser.parseString(
            ProtocolCodec.clipboardText(
                "request-5",
                ClipboardCopyResult(text, "source=test;finish=success"),
            ),
        ).asJsonObject

        assertEquals(ProtocolCodec.MAX_CLIPBOARD_CHARS - 1, response["text"].asString.length)
    }

    @Test
    fun clipboardPasteResponseReportsOnlyAcceptanceAndLengthDiagnostics() {
        val response = JsonParser.parseString(
            ProtocolCodec.clipboardPasteAck(
                "paste-3",
                ClipboardPasteResult(
                    true,
                    "source=test;finish=commit_accepted;inputLength=12",
                ),
            ),
        ).asJsonObject

        assertEquals("clipboard_paste_ack", response["type"].asString)
        assertEquals("paste-3", response["requestId"].asString)
        assertTrue(response["accepted"].asBoolean)
        assertEquals(
            "source=test;finish=commit_accepted;inputLength=12",
            response["diagnostic"].asString,
        )
    }

    @Test
    fun clipboardSyncResponseCarriesSequenceWithoutLeakingExtraContent() {
        val response = JsonParser.parseString(
            ProtocolCodec.clipboardSync(
                "poll-3",
                ClipboardSyncResult(
                    active = true,
                    sequence = 4,
                    text = "fresh Fold text",
                    diagnostic = "source=test;finish=stable;resultLength=15",
                ),
            ),
        ).asJsonObject

        assertEquals("clipboard_sync", response["type"].asString)
        assertEquals("poll-3", response["requestId"].asString)
        assertTrue(response["active"].asBoolean)
        assertEquals(4, response["sequence"].asLong)
        assertEquals("fresh Fold text", response["text"].asString)
    }
}
