package com.rohitvarma.foldbridge.transport

/**
 * Content-free pacing statistics for `mouse_move` arrival on the transport thread.
 *
 * A smooth cursor needs movement to arrive about as evenly as the mouse produced it. Wireless
 * ADB and relayed networks can instead deliver it in clumps separated by stalls. Gaps are kept
 * in a fixed 1 ms histogram, so recording allocates nothing. Gaps longer than [IDLE_GAP_MS]
 * mean the user stopped moving and are excluded.
 */
class MovementArrivalStats {
    private val histogram = IntArray(IDLE_GAP_MS + 1)
    private var hasArrival = false
    private var lastArrivalNanos = 0L
    private var started = false
    private var windowStartNanos = 0L
    private var moves = 0
    private var gaps = 0
    private var stalls = 0
    private var maximumGapMs = 0

    fun begin(nowNanos: Long) {
        histogram.fill(0)
        hasArrival = false
        started = true
        windowStartNanos = nowNanos
        moves = 0
        gaps = 0
        stalls = 0
        maximumGapMs = 0
    }

    fun record(nowNanos: Long) {
        if (!started) begin(nowNanos)
        moves++
        val previous = lastArrivalNanos
        val hadArrival = hasArrival
        lastArrivalNanos = nowNanos
        hasArrival = true
        if (!hadArrival) return
        val gapMs = ((nowNanos - previous) / NANOS_PER_MS).toInt()
        if (gapMs > IDLE_GAP_MS) return
        histogram[gapMs.coerceAtLeast(0)]++
        gaps++
        if (gapMs >= STALL_GAP_MS) stalls++
        if (gapMs > maximumGapMs) maximumGapMs = gapMs
    }

    /** True once [REPORT_INTERVAL_MS] of movement has accumulated since [begin]. */
    fun isReportDue(nowNanos: Long): Boolean =
        moves > 0 && nowNanos - windowStartNanos >= REPORT_INTERVAL_MS * NANOS_PER_MS

    /** Returns a one-line summary, or null when there was no movement to describe. */
    fun summary(nowNanos: Long): String? {
        if (moves == 0) return null
        val seconds = (nowNanos - windowStartNanos).coerceAtLeast(1L) / 1e9
        return "moves=$moves;seconds=${"%.1f".format(seconds)};" +
            "gapP50Ms=${percentile(0.50)};gapP95Ms=${percentile(0.95)};" +
            "gapP99Ms=${percentile(0.99)};gapMaxMs=$maximumGapMs;" +
            "stallsOver${STALL_GAP_MS}Ms=$stalls"
    }

    private fun percentile(fraction: Double): Int {
        if (gaps == 0) return 0
        val target = (gaps * fraction).toLong().coerceAtLeast(1L)
        var seen = 0L
        histogram.forEachIndexed { gapMs, count ->
            seen += count
            if (seen >= target) return gapMs
        }
        return IDLE_GAP_MS
    }

    companion object {
        const val IDLE_GAP_MS = 250
        const val STALL_GAP_MS = 25
        const val REPORT_INTERVAL_MS = 10_000L
        private const val NANOS_PER_MS = 1_000_000L
    }
}
