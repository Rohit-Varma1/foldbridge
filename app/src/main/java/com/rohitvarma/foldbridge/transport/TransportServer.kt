package com.rohitvarma.foldbridge.transport

import java.io.BufferedWriter
import java.io.IOException
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.nio.charset.StandardCharsets
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

class TransportServer(
    private val port: Int,
    private val displayGeometry: () -> DisplayGeometry,
    private val observer: TransportObserver,
    private val pointerInput: PointerInput = PointerInput.NONE,
    private val keyboardInput: KeyboardInput = KeyboardInput.NONE,
    private val clipboardSyncInput: ClipboardSyncInput = ClipboardSyncInput.NONE,
    private val androidActionInput: AndroidActionInput = AndroidActionInput.NONE,
    private val diagnostics: (String) -> Unit = {},
    private val clockNanos: () -> Long = System::nanoTime,
) {
    private val lifecycleLock = Any()

    @Volatile
    private var running = false

    @Volatile
    private var serverSocket: ServerSocket? = null

    /** The client whose session is being served, if any. */
    @Volatile
    private var clientSocket: Socket? = null

    /** The newest accepted client; an older one queued behind it never starts. */
    @Volatile
    private var latestClient: Socket? = null

    private var acceptExecutor: ExecutorService? = null
    private var sessionExecutor: ExecutorService? = null
    private var notifyExecutor: ExecutorService? = null

    /** The session that asked for display-size updates, and the size it last received. */
    private class GeometrySubscriber(val writer: BufferedWriter, var lastSent: DisplayGeometry)

    @Volatile
    private var geometrySubscriber: GeometrySubscriber? = null

    fun start() {
        synchronized(lifecycleLock) {
            if (running) return

            running = true
            observer.onSnapshot(TransportSnapshot(TransportState.STARTING, "Opening loopback listener"))
            sessionExecutor = Executors.newSingleThreadExecutor { runnable ->
                Thread(runnable, "FoldBridge-Transport").apply { isDaemon = true }
            }
            notifyExecutor = Executors.newSingleThreadExecutor { runnable ->
                Thread(runnable, "FoldBridge-Notify").apply { isDaemon = true }
            }
            acceptExecutor = Executors.newSingleThreadExecutor { runnable ->
                Thread(runnable, "FoldBridge-Accept").apply { isDaemon = true }
            }.also { it.execute(::runServer) }
        }
    }

    fun stop() {
        val executorsToStop: List<ExecutorService>
        synchronized(lifecycleLock) {
            if (!running && acceptExecutor == null) return

            running = false
            closeQuietly(clientSocket)
            closeQuietly(latestClient)
            closeQuietly(serverSocket)
            clientSocket = null
            latestClient = null
            serverSocket = null
            executorsToStop = listOfNotNull(acceptExecutor, sessionExecutor, notifyExecutor)
            acceptExecutor = null
            sessionExecutor = null
            notifyExecutor = null
            geometrySubscriber = null
        }

        executorsToStop.forEach { it.shutdownNow() }
        observer.onSnapshot(TransportSnapshot(TransportState.STOPPED, "Transport stopped"))
    }

    private fun runServer() {
        var fatalError: Throwable? = null
        try {
            val listener = ServerSocket().apply {
                reuseAddress = true
                bind(InetSocketAddress(InetAddress.getByName(LOOPBACK_ADDRESS), port), ACCEPT_BACKLOG)
            }
            serverSocket = listener
            val listenerAddress = "$LOOPBACK_ADDRESS:${listener.localPort}"
            observer.onSnapshot(
                TransportSnapshot(TransportState.LISTENING, listenerAddress),
            )

            while (running) {
                val client = listener.accept()
                if (!running) {
                    closeQuietly(client)
                    break
                }

                client.tcpNoDelay = true
                client.keepAlive = true
                admit(client, listenerAddress)
            }
        } catch (error: SocketException) {
            if (running) fatalError = error
        } catch (error: Throwable) {
            fatalError = error
        } finally {
            closeQuietly(clientSocket)
            closeQuietly(latestClient)
            closeQuietly(serverSocket)
            val executorsToRelease: List<ExecutorService>
            val publishStopped: Boolean
            synchronized(lifecycleLock) {
                clientSocket = null
                latestClient = null
                serverSocket = null
                publishStopped = running && fatalError == null
                running = false
                executorsToRelease = listOfNotNull(acceptExecutor, sessionExecutor, notifyExecutor)
                acceptExecutor = null
                sessionExecutor = null
                notifyExecutor = null
                geometrySubscriber = null
            }
            executorsToRelease.forEach { it.shutdown() }

            if (fatalError != null) {
                observer.onSnapshot(
                    TransportSnapshot(
                        TransportState.ERROR,
                        "Listener failed: ${fatalError.message ?: fatalError.javaClass.simpleName}",
                    ),
                )
            } else if (publishStopped) {
                observer.onSnapshot(TransportSnapshot(TransportState.STOPPED, "Transport stopped"))
            }
        }
    }

    /**
     * Tells a desktop that understands it that the phone's display changed size (rotation, fold
     * or unfold), so its model of the phone keeps matching the real edges. Safe to call from the
     * main thread: the socket write happens on a background thread.
     */
    fun onDisplayChanged() {
        val notifier = synchronized(lifecycleLock) { notifyExecutor } ?: return
        runCatching {
            notifier.execute {
                val subscriber = geometrySubscriber ?: return@execute
                val geometry = displayGeometry()
                if (geometry == subscriber.lastSent) return@execute
                runCatching { subscriber.writer.sendLine(ProtocolCodec.displayGeometry(geometry)) }
                    .onSuccess {
                        subscriber.lastSent = geometry
                        diagnostics("transport;display_geometry=${geometry.width}x${geometry.height}")
                    }
            }
        }
    }

    /**
     * Queues [client] for the session thread. After a wireless drop the previous connection can
     * stay half-open until the idle timeout, so a reconnecting desktop would wait behind it.
     * When a session is active, the newcomer must first send a matching FoldBridge hello; it
     * then replaces the old session, whose cleanup finishes before the new one starts. Any
     * other connection is closed without disturbing the active session.
     */
    private fun admit(client: Socket, listenerAddress: String) {
        val reader = BoundedLineReader(
            InputStreamReader(client.getInputStream(), StandardCharsets.UTF_8),
            ProtocolCodec.MAX_LINE_CHARS,
        )
        var firstLine: String? = null
        val active = latestClient
        if (active != null && !active.isClosed) {
            firstLine = readTakeoverHello(client, reader)
            if (firstLine == null) {
                closeQuietly(client)
                return
            }
            diagnostics("transport;finish=replacing_previous_session")
            closeQuietly(active)
        }
        client.soTimeout = CLIENT_IDLE_TIMEOUT_MS
        latestClient = client
        val sessions = synchronized(lifecycleLock) { sessionExecutor }
        if (sessions == null) {
            closeQuietly(client)
            return
        }
        sessions.execute { serve(client, reader, firstLine, listenerAddress) }
    }

    private fun readTakeoverHello(client: Socket, reader: BoundedLineReader): String? = try {
        client.soTimeout = TAKEOVER_HELLO_TIMEOUT_MS
        val line = reader.readLine()
        val hello = line?.let(ProtocolCodec::decode) as? IncomingMessage.Hello
        line.takeIf {
            hello != null &&
                hello.version == ProtocolCodec.VERSION &&
                hello.appVersion == ProtocolCodec.APP_VERSION
        }
    } catch (_: Exception) {
        null
    }

    private fun serve(
        client: Socket,
        reader: BoundedLineReader,
        firstLine: String?,
        listenerAddress: String,
    ) {
        if (!running || client !== latestClient || client.isClosed) {
            closeQuietly(client)
            return
        }
        clientSocket = client
        try {
            handleClient(client, reader, firstLine)
        } finally {
            closeQuietly(client)
            clientSocket = null
        }
        if (running && latestClient === client) {
            observer.onSnapshot(TransportSnapshot(TransportState.LISTENING, listenerAddress))
        }
    }

    private fun handleClient(client: Socket, reader: BoundedLineReader, firstLine: String?) {
        val address = client.remoteSocketAddress?.toString() ?: "ADB client"
        observer.onSnapshot(
            TransportSnapshot(TransportState.CONNECTED, "Waiting for handshake", address),
        )

        var handshakeComplete = false
        var sessionId: String? = null
        val arrival = MovementArrivalStats()
        fun reportArrival(reason: String) {
            arrival.summary(clockNanos())?.let { diagnostics("pointer_arrival;reason=$reason;$it") }
        }
        val writer = BufferedWriter(OutputStreamWriter(client.getOutputStream(), StandardCharsets.UTF_8))

        var pendingLine = firstLine
        try {
            while (running && !client.isClosed) {
                val line = pendingLine ?: reader.readLine() ?: break
                pendingLine = null
                when (val message = ProtocolCodec.decode(line)) {
                    is IncomingMessage.Hello -> {
                        if (message.version != ProtocolCodec.VERSION) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "unsupported_version",
                                    "Android supports protocol ${ProtocolCodec.VERSION}",
                                ),
                            )
                            break
                        }
                        if (message.appVersion != ProtocolCodec.APP_VERSION) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "build_mismatch",
                                    "Android ${ProtocolCodec.APP_VERSION} requires matching Windows ${ProtocolCodec.APP_VERSION}",
                                ),
                            )
                            break
                        }

                        sessionId = message.sessionId
                        if (!handshakeComplete) {
                            pointerInput.onSessionStarted()
                            keyboardInput.onSessionStarted()
                        }
                        handshakeComplete = true
                        val geometry = displayGeometry()
                        writer.sendLine(ProtocolCodec.helloAck(geometry))
                        geometrySubscriber =
                            if (ProtocolCodec.FEATURE_DISPLAY_GEOMETRY in message.features) {
                                GeometrySubscriber(writer, geometry)
                            } else {
                                null
                            }
                        observer.onSnapshot(
                            TransportSnapshot(
                                TransportState.CONNECTED,
                                "Handshake OK (protocol v${ProtocolCodec.VERSION})",
                                address,
                                sessionId,
                            ),
                        )
                    }

                    is IncomingMessage.Ping -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error("handshake_required", "Send hello before ping"),
                            )
                            break
                        }
                        writer.sendLine(ProtocolCodec.pong(message.timestampMs))
                    }

                    is IncomingMessage.ControlEnter -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before control input",
                                ),
                            )
                            break
                        }
                        val readiness = runCatching {
                            pointerInput.enterAt(
                                message.edge,
                                message.normalizedPosition,
                                message.destinations,
                            )
                        }.getOrElse {
                            PointerReadyResult(
                                false,
                                "source=pointer;finish=entry_exception",
                            )
                        }
                        if (readiness.ready) {
                            clipboardSyncInput.startControlSession()
                            keyboardInput.onControlEntered()
                            arrival.begin(clockNanos())
                        } else {
                            clipboardSyncInput.stopControlSession()
                            keyboardInput.onControlExited()
                            pointerInput.exit()
                        }
                        writer.sendLine(ProtocolCodec.controlEnterAck(readiness))
                    }

                    IncomingMessage.ControlExit -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before control input",
                                ),
                            )
                            break
                        }
                        clipboardSyncInput.stopControlSession()
                        keyboardInput.onControlExited()
                        pointerInput.exit()
                        reportArrival("exit")
                        arrival.begin(clockNanos())
                    }

                    is IncomingMessage.MouseMove -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before mouse input",
                                ),
                            )
                            break
                        }
                        pointerInput.moveBy(message.dx, message.dy)
                        val now = clockNanos()
                        arrival.record(now)
                        if (arrival.isReportDue(now)) {
                            reportArrival("interval")
                            arrival.begin(now)
                        }
                    }

                    is IncomingMessage.MouseDown -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before mouse input",
                                ),
                            )
                            break
                        }
                        pointerInput.buttonDown(message.button)
                    }

                    is IncomingMessage.MouseUp -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before mouse input",
                                ),
                            )
                            break
                        }
                        pointerInput.buttonUp(message.button)
                    }

                    is IncomingMessage.MouseWheel -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before mouse input",
                                ),
                            )
                            break
                        }
                        pointerInput.scrollBy(message.delta)
                        if (message.horizontalSwipe != 0) pointerInput.swipeHorizontally(message.horizontalSwipe)
                    }

                    is IncomingMessage.TouchScroll -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before mouse input",
                                ),
                            )
                            break
                        }
                        pointerInput.touchScroll(message.phase, message.dyDp)
                    }

                    is IncomingMessage.TextInput -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before keyboard input",
                                ),
                            )
                            break
                        }
                        keyboardInput.commitText(message.text)
                    }

                    is IncomingMessage.KeyCommand -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before keyboard input",
                                ),
                            )
                            break
                        }
                        keyboardInput.command(message.command)
                    }

                    is IncomingMessage.ClipboardPaste -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before clipboard input",
                                ),
                            )
                            break
                        }
                        writer.sendLine(
                            ProtocolCodec.clipboardPasteAck(
                                message.requestId,
                                keyboardInput.pasteText(message.text),
                            ),
                        )
                    }

                    is IncomingMessage.ClipboardRead -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before clipboard input",
                                ),
                            )
                            break
                        }
                        writer.sendLine(
                            ProtocolCodec.clipboardText(
                                message.requestId,
                                keyboardInput.copySelection(message.cut),
                            ),
                        )
                    }

                    is IncomingMessage.ClipboardPoll -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before clipboard input",
                                ),
                            )
                            break
                        }
                        writer.sendLine(
                            ProtocolCodec.clipboardSync(
                                message.requestId,
                                clipboardSyncInput.poll(message.afterSequence),
                            ),
                        )
                    }

                    is IncomingMessage.AndroidActionMessage -> {
                        if (!handshakeComplete) {
                            writer.sendLine(
                                ProtocolCodec.error(
                                    "handshake_required",
                                    "Send hello before Android actions",
                                ),
                            )
                            break
                        }
                        androidActionInput.perform(message.action)
                    }

                    is IncomingMessage.Unknown -> Unit
                }
            }
        } catch (error: ProtocolException) {
            runCatching {
                writer.sendLine(ProtocolCodec.error("bad_message", error.message ?: "Invalid message"))
            }
        } catch (_: IOException) {
            // A disconnect or service stop closes the socket and returns to the accept loop.
        } finally {
            reportArrival("session_end")
            geometrySubscriber?.takeIf { it.writer === writer }?.let { geometrySubscriber = null }
            clipboardSyncInput.stopControlSession()
            keyboardInput.onControlExited()
            if (handshakeComplete) {
                pointerInput.onSessionEnded()
                keyboardInput.onSessionEnded()
            }
        }
    }

    /** Replies and display-size updates come from different threads; one line at a time. */
    private fun BufferedWriter.sendLine(line: String) = synchronized(this) {
        write(line)
        newLine()
        flush()
    }

    private fun closeQuietly(socket: AutoCloseable?) {
        try {
            socket?.close()
        } catch (_: Exception) {
            // Cleanup is best effort; the lifecycle owner still releases its references.
        }
    }

    companion object {
        const val DEFAULT_PORT = 19_772
        const val LOOPBACK_ADDRESS = "127.0.0.1"
        private const val CLIENT_IDLE_TIMEOUT_MS = 15_000
        private const val TAKEOVER_HELLO_TIMEOUT_MS = 3_000
        private const val ACCEPT_BACKLOG = 4
    }
}
