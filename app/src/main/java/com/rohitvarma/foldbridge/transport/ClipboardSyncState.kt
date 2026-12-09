package com.rohitvarma.foldbridge.transport

/** Keeps only the newest clipboard event for the current Fold-control session. */
internal class ClipboardSyncState {
    private var active = false
    private var sequence = 0L
    private var latestText: String? = null
    private var latestDiagnostic = "source=android;finish=no_change;resultLength=0"

    @Synchronized
    fun start() {
        active = true
        sequence = 0
        latestText = null
        latestDiagnostic = "source=android;finish=no_change;resultLength=0"
    }

    @Synchronized
    fun publish(text: String?, diagnostic: String) {
        if (!active) return
        sequence++
        latestText = text?.boundedClipboardText()
        latestDiagnostic = diagnostic
    }

    @Synchronized
    fun poll(afterSequence: Long): ClipboardSyncResult {
        if (!active) {
            return ClipboardSyncResult(
                active = false,
                sequence = 0,
                text = null,
                diagnostic = "source=android;finish=inactive;resultLength=0",
            )
        }
        val hasNewEvent = sequence > afterSequence
        return ClipboardSyncResult(
            active = true,
            sequence = sequence,
            text = latestText.takeIf { hasNewEvent },
            diagnostic = if (hasNewEvent) {
                latestDiagnostic
            } else {
                "source=android;finish=no_change;resultLength=0"
            },
        )
    }

    @Synchronized
    fun stop() {
        active = false
        sequence = 0
        latestText = null
        latestDiagnostic = "source=android;finish=inactive;resultLength=0"
    }
}

internal fun String.boundedClipboardText(): String {
    if (length <= ProtocolCodec.MAX_CLIPBOARD_CHARS) return this
    var end = ProtocolCodec.MAX_CLIPBOARD_CHARS
    if (this[end - 1].isHighSurrogate() && this[end].isLowSurrogate()) end--
    return substring(0, end)
}
