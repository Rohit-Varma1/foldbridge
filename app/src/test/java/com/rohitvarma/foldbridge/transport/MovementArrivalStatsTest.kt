package com.rohitvarma.foldbridge.transport

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MovementArrivalStatsTest {
    @Test
    fun reportsNothingWithoutMovement() {
        val stats = MovementArrivalStats()
        stats.begin(ms(0))

        assertNull(stats.summary(ms(5_000)))
        assertFalse(stats.isReportDue(ms(20_000)))
    }

    @Test
    fun describesEvenlyPacedMovement() {
        val stats = MovementArrivalStats()
        stats.begin(ms(0))
        for (index in 1..1_000) stats.record(ms(index * 8L))

        val summary = stats.summary(ms(8_000))!!

        assertTrue(summary, summary.startsWith("moves=1000;seconds=8.0;"))
        assertTrue(summary, summary.contains("gapP50Ms=8;gapP95Ms=8;gapP99Ms=8;gapMaxMs=8;"))
        assertTrue(summary, summary.endsWith("stallsOver25Ms=0"))
    }

    @Test
    fun countsClumpsSeparatedByNetworkStalls() {
        val stats = MovementArrivalStats()
        stats.begin(ms(0))
        // Ten clumps of five moves each, 40 ms apart: a relayed link waiting on round trips.
        var now = 0L
        repeat(10) {
            now += 40
            repeat(5) { stats.record(ms(now)) }
        }

        val summary = stats.summary(ms(now))!!

        assertTrue(summary, summary.contains("gapP50Ms=0;"))
        assertTrue(summary, summary.contains("gapMaxMs=40;"))
        assertTrue(summary, summary.endsWith("stallsOver25Ms=9"))
    }

    @Test
    fun ignoresPausesWhenTheUserStopsMoving() {
        val stats = MovementArrivalStats()
        stats.begin(ms(0))
        stats.record(ms(10))
        stats.record(ms(18))
        stats.record(ms(3_000))
        stats.record(ms(3_008))

        val summary = stats.summary(ms(3_008))!!

        assertTrue(summary, summary.contains("gapMaxMs=8;"))
        assertTrue(summary, summary.endsWith("stallsOver25Ms=0"))
    }

    @Test
    fun becomesDueAfterTheReportIntervalAndResetsOnBegin() {
        val stats = MovementArrivalStats()
        stats.begin(ms(0))
        stats.record(ms(1))

        assertFalse(stats.isReportDue(ms(9_999)))
        assertTrue(stats.isReportDue(ms(10_000)))

        stats.begin(ms(10_000))
        assertNull(stats.summary(ms(10_001)))
        assertEquals(false, stats.isReportDue(ms(20_001)))
    }

    private fun ms(value: Long): Long = value * 1_000_000L
}
