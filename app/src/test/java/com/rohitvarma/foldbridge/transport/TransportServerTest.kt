package com.rohitvarma.foldbridge.transport

import com.google.gson.JsonParser
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.atomic.AtomicInteger

class TransportServerTest {
    private var server: TransportServer? = null

    @After
    fun tearDown() {
        server?.stop()
    }

    @Test
    fun completesHandshakeAndHeartbeatOnLoopback() {
        val listening = CountDownLatch(1)
        val listeningAddress = AtomicReference<String>()
        server = TransportServer(
            port = 0,
            displayGeometry = { DisplayGeometry(2184, 1968) },
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.LISTENING) {
                    listeningAddress.set(snapshot.detail)
                    listening.countDown()
                }
            },
        ).also { it.start() }

        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        val port = listeningAddress.get().substringAfterLast(':').toInt()

        Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
            val reader = BufferedReader(
                InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8),
            )
            val writer = BufferedWriter(
                OutputStreamWriter(socket.getOutputStream(), StandardCharsets.UTF_8),
            )

            writer.sendLine(
                """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"jvm-test"}""",
            )
            val helloAck = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("hello_ack", helloAck["type"].asString)
            assertEquals(2184, helloAck["displayWidth"].asInt)
            assertEquals(1968, helloAck["displayHeight"].asInt)

            writer.sendLine("""{"type":"ping","timestampMs":123456789}""")
            val pong = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("pong", pong["type"].asString)
            assertEquals(123456789L, pong["timestampMs"].asLong)
        }
    }

    @Test
    fun rejectsMismatchedDesktopBuildBeforeStartingSession() {
        val listening = CountDownLatch(1)
        val listeningAddress = AtomicReference<String>()
        val sessionStarts = AtomicInteger()
        server = TransportServer(
            port = 0,
            displayGeometry = { DisplayGeometry(2184, 1968) },
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.LISTENING) {
                    listeningAddress.set(snapshot.detail)
                    listening.countDown()
                }
            },
            pointerInput = object : PointerInput {
                override fun moveBy(dx: Int, dy: Int) = Unit
                override fun onSessionStarted() {
                    sessionStarts.incrementAndGet()
                }
            },
        ).also { it.start() }

        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        val port = listeningAddress.get().substringAfterLast(':').toInt()
        Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
            val reader = BufferedReader(
                InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8),
            )
            val writer = BufferedWriter(
                OutputStreamWriter(socket.getOutputStream(), StandardCharsets.UTF_8),
            )
            writer.sendLine(
                """{"type":"hello","version":2,"appVersion":"0.10.6","sessionId":"mismatch"}""",
            )
            val response = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("error", response["type"].asString)
            assertEquals("build_mismatch", response["code"].asString)
            assertEquals(0, sessionStarts.get())
        }
    }

    @Test
    fun deliversPointerAndKeyboardInputOnlyDuringHandshakeSession() {
        val listening = CountDownLatch(1)
        val sessionEnded = CountDownLatch(1)
        val keyboardSessionEnded = CountDownLatch(1)
        val controlEntered = CountDownLatch(1)
        val controlExited = CountDownLatch(1)
        val mouseDown = CountDownLatch(1)
        val mouseUp = CountDownLatch(1)
        val mouseWheel = CountDownLatch(1)
        val horizontalSwipe = CountDownLatch(1)
        val textInput = CountDownLatch(1)
        val keyCommand = CountDownLatch(1)
        val androidAction = CountDownLatch(1)
        val listeningAddress = AtomicReference<String>()
        val movement = AtomicReference<Pair<Int, Int>>()
        val entryHeight = AtomicReference<Double>()
        val entryDestinations = AtomicReference<List<EdgeDestination>>()
        val sessionStarts = AtomicInteger()
        val keyboardSessionStarts = AtomicInteger()
        val committedText = AtomicReference<String>()
        val committedCommand = AtomicReference<KeyboardCommand>()
        val performedAction = AtomicReference<AndroidAction>()
        server = TransportServer(
            port = 0,
            displayGeometry = { DisplayGeometry(2184, 1968) },
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.LISTENING) {
                    listeningAddress.set(snapshot.detail)
                    listening.countDown()
                }
            },
            pointerInput = object : PointerInput {
                override fun onSessionStarted() {
                    sessionStarts.incrementAndGet()
                }

                override fun moveBy(dx: Int, dy: Int) {
                    movement.set(dx to dy)
                }

                override fun enterAt(
                    edge: PointerEdge,
                    normalizedPosition: Double,
                    destinations: List<EdgeDestination>,
                ): PointerReadyResult {
                    assertEquals(PointerEdge.LEFT, edge)
                    entryHeight.set(normalizedPosition)
                    entryDestinations.set(destinations)
                    controlEntered.countDown()
                    return PointerReadyResult(true, "source=test;finish=attached")
                }

                override fun exit() {
                    controlExited.countDown()
                }

                override fun buttonDown(button: MouseButton) {
                    if (button == MouseButton.LEFT) mouseDown.countDown()
                }

                override fun buttonUp(button: MouseButton) {
                    if (button == MouseButton.LEFT) mouseUp.countDown()
                }

                override fun scrollBy(delta: Int) {
                    if (delta == -120) mouseWheel.countDown()
                }

                override fun swipeHorizontally(direction: Int) {
                    if (direction == -1) horizontalSwipe.countDown()
                }

                override fun onSessionEnded() {
                    sessionEnded.countDown()
                }
            },
            keyboardInput = object : KeyboardInput {
                override fun onSessionStarted() {
                    keyboardSessionStarts.incrementAndGet()
                }

                override fun commitText(text: String) {
                    committedText.set(text)
                    textInput.countDown()
                }

                override fun command(command: KeyboardCommand) {
                    committedCommand.set(command)
                    keyCommand.countDown()
                }

                override fun onSessionEnded() {
                    keyboardSessionEnded.countDown()
                }
            },
            androidActionInput = AndroidActionInput { action ->
                performedAction.set(action)
                androidAction.countDown()
            },
        ).also { it.start() }

        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        val port = listeningAddress.get().substringAfterLast(':').toInt()

        Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
            val reader = BufferedReader(
                InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8),
            )
            val writer = BufferedWriter(
                OutputStreamWriter(socket.getOutputStream(), StandardCharsets.UTF_8),
            )
            writer.sendLine(
                """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"pointer-test"}""",
            )
            assertEquals("hello_ack", JsonParser.parseString(reader.readLine()).asJsonObject["type"].asString)
            writer.sendLine(
                """{"type":"control_enter","normalizedY":0.625,"destinations":[{"edge":"left","label":"Laptop"},{"edge":"right","label":"Monitor"}]}""",
            )
            val entryAck = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("control_enter_ack", entryAck["type"].asString)
            assertTrue(entryAck["ready"].asBoolean)
            writer.sendLine("""{"type":"mouse_move","dx":21,"dy":-8}""")
            writer.sendLine("""{"type":"mouse_down","button":"left"}""")
            writer.sendLine("""{"type":"mouse_up","button":"left"}""")
            writer.sendLine("""{"type":"mouse_wheel","delta":-120}""")
            writer.sendLine("""{"type":"mouse_wheel","delta":0,"horizontalSwipe":-1}""")
            writer.sendLine("""{"type":"text_input","text":"Fold"}""")
            writer.sendLine("""{"type":"key_command","command":"backspace"}""")
            writer.sendLine("""{"type":"android_action","action":"app_search"}""")
            writer.sendLine("""{"type":"control_exit"}""")

            val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(2)
            while (movement.get() == null && System.nanoTime() < deadline) {
                Thread.yield()
            }
            assertEquals(21 to -8, movement.get())
            assertTrue("Control entry was not delivered", controlEntered.await(2, TimeUnit.SECONDS))
            assertEquals(0.625, entryHeight.get(), 0.0)
            assertEquals(
                listOf(
                    EdgeDestination(PointerEdge.LEFT, "Laptop"),
                    EdgeDestination(PointerEdge.RIGHT, "Monitor"),
                ),
                entryDestinations.get(),
            )
            assertTrue("Control exit was not delivered", controlExited.await(2, TimeUnit.SECONDS))
            assertTrue("Mouse down was not delivered", mouseDown.await(2, TimeUnit.SECONDS))
            assertTrue("Mouse up was not delivered", mouseUp.await(2, TimeUnit.SECONDS))
            assertTrue("Mouse wheel was not delivered", mouseWheel.await(2, TimeUnit.SECONDS))
            assertTrue("Horizontal swipe was not delivered", horizontalSwipe.await(2, TimeUnit.SECONDS))
            assertTrue("Text input was not delivered", textInput.await(2, TimeUnit.SECONDS))
            assertEquals("Fold", committedText.get())
            assertTrue("Key command was not delivered", keyCommand.await(2, TimeUnit.SECONDS))
            assertEquals(KeyboardCommand.BACKSPACE, committedCommand.get())
            assertTrue("Android action was not delivered", androidAction.await(2, TimeUnit.SECONDS))
            assertEquals(AndroidAction.APP_SEARCH, performedAction.get())
        }

        assertTrue("Pointer session did not end", sessionEnded.await(2, TimeUnit.SECONDS))
        assertTrue("Keyboard session did not end", keyboardSessionEnded.await(2, TimeUnit.SECONDS))
        assertEquals(1, sessionStarts.get())
        assertEquals(1, keyboardSessionStarts.get())
    }

    @Test
    fun startIsIdempotent() {
        val listening = CountDownLatch(1)
        val startCount = AtomicInteger()
        server = TransportServer(
            port = 0,
            displayGeometry = { DisplayGeometry(1, 1) },
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.STARTING) startCount.incrementAndGet()
                if (snapshot.state == TransportState.LISTENING) listening.countDown()
            },
        )

        server?.start()
        server?.start()

        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        assertEquals(1, startCount.get())
    }

    @Test
    fun rejectsControlEntryWhenPointerServiceIsUnavailable() {
        val listening = CountDownLatch(1)
        val listeningAddress = AtomicReference<String>()
        val syncStarts = AtomicInteger()
        server = TransportServer(
            port = 0,
            displayGeometry = { DisplayGeometry(2184, 1968) },
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.LISTENING) {
                    listeningAddress.set(snapshot.detail)
                    listening.countDown()
                }
            },
            clipboardSyncInput = object : ClipboardSyncInput {
                override fun startControlSession() {
                    syncStarts.incrementAndGet()
                }

                override fun poll(afterSequence: Long) = ClipboardSyncResult(
                    active = false,
                    sequence = 0,
                    text = null,
                    diagnostic = "source=test;finish=inactive;resultLength=0",
                )

                override fun stopControlSession() = Unit
            },
        ).also { it.start() }

        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        val port = listeningAddress.get().substringAfterLast(':').toInt()
        Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
            val reader = BufferedReader(
                InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8),
            )
            val writer = BufferedWriter(
                OutputStreamWriter(socket.getOutputStream(), StandardCharsets.UTF_8),
            )
            writer.sendLine(
                """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"pointer-missing"}""",
            )
            assertEquals(
                "hello_ack",
                JsonParser.parseString(reader.readLine()).asJsonObject["type"].asString,
            )
            writer.sendLine(
                """{"type":"control_enter","edge":"left","normalizedPosition":0.5}""",
            )
            val response = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("control_enter_ack", response["type"].asString)
            assertTrue(!response["ready"].asBoolean)
            assertEquals(
                "source=pointer;finish=no_handler",
                response["diagnostic"].asString,
            )
        }
        assertEquals(0, syncStarts.get())
    }

    @Test
    fun supportsExplicitClipboardPasteAndSelectionCopy() {
        val listening = CountDownLatch(1)
        val pasted = CountDownLatch(1)
        val listeningAddress = AtomicReference<String>()
        val pastedText = AtomicReference<String>()
        val cutRequested = AtomicReference<Boolean>()
        val syncStarts = AtomicInteger()
        val syncStops = AtomicInteger()
        val keyboardControl = java.util.Collections.synchronizedList(mutableListOf<String>())
        server = TransportServer(
            port = 0,
            displayGeometry = { DisplayGeometry(2184, 1968) },
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.LISTENING) {
                    listeningAddress.set(snapshot.detail)
                    listening.countDown()
                }
            },
            keyboardInput = object : KeyboardInput {
                override fun onControlEntered() {
                    keyboardControl += "entered"
                }

                override fun onControlExited() {
                    keyboardControl += "exited"
                }

                override fun commitText(text: String) = Unit

                override fun pasteText(text: String): ClipboardPasteResult {
                    pastedText.set(text)
                    pasted.countDown()
                    return ClipboardPasteResult(
                        true,
                        "source=test;finish=commit_accepted;inputLength=${text.length}",
                    )
                }

                override fun command(command: KeyboardCommand) = Unit

                override fun copySelection(cut: Boolean): ClipboardCopyResult {
                    cutRequested.set(cut)
                    return ClipboardCopyResult(
                        "Fold selection",
                        "source=test;finish=success;resultLength=14",
                    )
                }
            },
            pointerInput = object : PointerInput {
                override fun moveBy(dx: Int, dy: Int) = Unit

                override fun enterAt(
                    edge: PointerEdge,
                    normalizedPosition: Double,
                ) = PointerReadyResult(true, "source=test;finish=attached")
            },
            clipboardSyncInput = object : ClipboardSyncInput {
                override fun startControlSession() {
                    syncStarts.incrementAndGet()
                }

                override fun poll(afterSequence: Long) = ClipboardSyncResult(
                    active = true,
                    sequence = 1,
                    text = "Toolbar copy",
                    diagnostic = "source=test;finish=stable;resultLength=12",
                )

                override fun stopControlSession() {
                    syncStops.incrementAndGet()
                }
            },
        ).also { it.start() }

        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        val port = listeningAddress.get().substringAfterLast(':').toInt()
        Socket(InetAddress.getLoopbackAddress(), port).use { socket ->
            val reader = BufferedReader(
                InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8),
            )
            val writer = BufferedWriter(
                OutputStreamWriter(socket.getOutputStream(), StandardCharsets.UTF_8),
            )
            writer.sendLine(
                """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"clipboard-test"}""",
            )
            assertEquals("hello_ack", JsonParser.parseString(reader.readLine()).asJsonObject["type"].asString)
            writer.sendLine("""{"type":"control_enter","edge":"left","normalizedPosition":0.5}""")
            val entryAck = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("control_enter_ack", entryAck["type"].asString)
            assertTrue(entryAck["ready"].asBoolean)
            // The keyboard may only stay selected between a confirmed entry and the exit.
            assertEquals(listOf("entered"), keyboardControl.toList())
            writer.sendLine(
                """{"type":"clipboard_paste","requestId":"paste-1","text":"Windows text"}""",
            )
            val pasteResponse = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("clipboard_paste_ack", pasteResponse["type"].asString)
            assertEquals("paste-1", pasteResponse["requestId"].asString)
            assertTrue(pasteResponse["accepted"].asBoolean)
            assertTrue("Clipboard paste was not delivered", pasted.await(2, TimeUnit.SECONDS))
            assertEquals("Windows text", pastedText.get())

            writer.sendLine(
                """{"type":"clipboard_read","requestId":"copy-1","operation":"cut"}""",
            )
            val response = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("clipboard_text", response["type"].asString)
            assertEquals("copy-1", response["requestId"].asString)
            assertEquals("Fold selection", response["text"].asString)
            assertEquals(
                "source=test;finish=success;resultLength=14",
                response["diagnostic"].asString,
            )
            assertEquals(true, cutRequested.get())

            writer.sendLine(
                """{"type":"clipboard_poll","requestId":"poll-1","afterSequence":0}""",
            )
            val syncResponse = JsonParser.parseString(reader.readLine()).asJsonObject
            assertEquals("clipboard_sync", syncResponse["type"].asString)
            assertEquals("poll-1", syncResponse["requestId"].asString)
            assertEquals(1, syncResponse["sequence"].asLong)
            assertEquals("Toolbar copy", syncResponse["text"].asString)
            writer.sendLine("""{"type":"control_exit"}""")
            writer.sendLine("""{"type":"ping","timestampMs":15}""")
            assertEquals("pong", JsonParser.parseString(reader.readLine()).asJsonObject["type"].asString)
            assertEquals(listOf("entered", "exited"), keyboardControl.take(2))
        }
        assertEquals(1, syncStarts.get())
        assertTrue(syncStops.get() >= 1)
    }

    @Test
    fun bindFailureIsReportedOnceWithoutRetryLoop() {
        ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { blocker ->
            val failed = CountDownLatch(1)
            val errorCount = AtomicInteger()
            server = TransportServer(
                port = blocker.localPort,
                displayGeometry = { DisplayGeometry(1, 1) },
                observer = TransportObserver { snapshot ->
                    if (snapshot.state == TransportState.ERROR) {
                        errorCount.incrementAndGet()
                        failed.countDown()
                    }
                },
            ).also { it.start() }

            assertTrue("Bind failure was not reported", failed.await(2, TimeUnit.SECONDS))
            Thread.sleep(150)
            assertEquals(1, errorCount.get())
        }
    }

    @Test
    fun reconnectingDesktopReplacesAStaleSession() {
        val events = java.util.Collections.synchronizedList(mutableListOf<String>())
        val port = startServer(
            object : PointerInput {
                override fun moveBy(dx: Int, dy: Int) = Unit
                override fun onSessionStarted() { events += "start" }
                override fun onSessionEnded() { events += "end" }
            },
        )

        TestClient(port).use { stale ->
            assertEquals("hello_ack", stale.hello("stale")["type"].asString)
            TestClient(port).use { fresh ->
                // The old connection is still open, as after a silent wireless drop.
                assertEquals("hello_ack", fresh.hello("fresh")["type"].asString)
                assertEquals(null, stale.reader.readLine())
                assertEquals(listOf("start", "end", "start"), events.toList())
                assertEquals("pong", fresh.ping()["type"].asString)
            }
        }
    }

    @Test
    fun strayConnectionCannotReplaceAWorkingSession() {
        val port = startServer(PointerInput.NONE)

        TestClient(port).use { desktop ->
            assertEquals("hello_ack", desktop.hello("desktop")["type"].asString)
            TestClient(port).use { stray ->
                stray.writer.sendLine("""{"type":"hello","version":2,"appVersion":"0.10.6","sessionId":"old"}""")
                assertEquals(null, stray.reader.readLine())
            }
            TestClient(port).use { garbage ->
                garbage.writer.sendLine("GET / HTTP/1.1")
                assertEquals(null, garbage.reader.readLine())
            }
            TestClient(port).use { silent ->
                // Sends nothing; it is dropped after the takeover window.
                assertEquals(null, silent.reader.readLine())
            }
            assertEquals("pong", desktop.ping()["type"].asString)
        }
    }

    @Test
    fun sendsDisplaySizeChangesOnlyToDesktopsThatAskForThem() {
        val geometry = AtomicReference(DisplayGeometry(1080, 2410))
        val port = startServer(PointerInput.NONE, displayGeometry = { geometry.get() })

        TestClient(port).use { desktop ->
            desktop.writer.sendLine(
                """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"new","features":["display_geometry"]}""",
            )
            assertEquals(1080, JsonParser.parseString(desktop.reader.readLine()).asJsonObject["displayWidth"].asInt)
            geometry.set(DisplayGeometry(2410, 1080))
            server!!.onDisplayChanged()
            val update = JsonParser.parseString(desktop.reader.readLine()).asJsonObject
            assertEquals("display_geometry", update["type"].asString)
            assertEquals(2410, update["displayWidth"].asInt)
            assertEquals(1080, update["displayHeight"].asInt)
            // An unchanged size is not repeated.
            server!!.onDisplayChanged()
            assertEquals("pong", desktop.ping()["type"].asString)
        }

        TestClient(port).use { olderDesktop ->
            assertEquals("hello_ack", olderDesktop.hello("old")["type"].asString)
            geometry.set(DisplayGeometry(1080, 2410))
            server!!.onDisplayChanged()
            // Older desktops read replies strictly in order, so they never get the update.
            assertEquals("pong", olderDesktop.ping()["type"].asString)
        }
    }

    private fun startServer(
        pointerInput: PointerInput,
        displayGeometry: () -> DisplayGeometry = { DisplayGeometry(1080, 2410) },
    ): Int {
        val listening = CountDownLatch(1)
        val listeningAddress = AtomicReference<String>()
        server = TransportServer(
            port = 0,
            displayGeometry = displayGeometry,
            observer = TransportObserver { snapshot ->
                if (snapshot.state == TransportState.LISTENING && listeningAddress.get() == null) {
                    listeningAddress.set(snapshot.detail)
                    listening.countDown()
                }
            },
            pointerInput = pointerInput,
        ).also { it.start() }
        assertTrue("Server did not begin listening", listening.await(2, TimeUnit.SECONDS))
        return listeningAddress.get().substringAfterLast(':').toInt()
    }

    private inner class TestClient(port: Int) : AutoCloseable {
        private val socket = Socket(InetAddress.getLoopbackAddress(), port).apply { soTimeout = 6_000 }
        val reader = BufferedReader(InputStreamReader(socket.getInputStream(), StandardCharsets.UTF_8))
        val writer = BufferedWriter(OutputStreamWriter(socket.getOutputStream(), StandardCharsets.UTF_8))

        fun hello(sessionId: String) = request(
            """{"type":"hello","version":2,"appVersion":"0.10.25-dev","sessionId":"$sessionId"}""",
        )

        fun ping() = request("""{"type":"ping","timestampMs":1}""")

        private fun request(line: String): com.google.gson.JsonObject {
            writer.sendLine(line)
            return JsonParser.parseString(reader.readLine()).asJsonObject
        }

        override fun close() = socket.close()
    }

    private fun BufferedWriter.sendLine(line: String) {
        write(line)
        newLine()
        flush()
    }
}
