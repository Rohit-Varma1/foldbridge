package com.rohitvarma.foldbridge.transport

import java.io.Reader
import java.io.StringReader
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.fail
import org.junit.Test

class BoundedLineReaderTest {
    @Test
    fun readsLinesSplitAcrossSmallReads() {
        val reader = BoundedLineReader(TrickleReader("one\ntwo\r\n\nthree\n", chunk = 2), 100)

        assertEquals("one", reader.readLine())
        assertEquals("two", reader.readLine())
        assertEquals("", reader.readLine())
        assertEquals("three", reader.readLine())
        assertNull(reader.readLine())
    }

    @Test
    fun returnsAFinalLineWithoutTerminatorAtEndOfStream() {
        val reader = BoundedLineReader(StringReader("first\nlast"), 100)

        assertEquals("first", reader.readLine())
        assertEquals("last", reader.readLine())
        assertNull(reader.readLine())
    }

    @Test
    fun dropsCarriageReturnsAnywhereInTheLine() {
        val reader = BoundedLineReader(TrickleReader("a\rb\r\r\n", chunk = 1), 100)

        assertEquals("ab", reader.readLine())
    }

    @Test
    fun acceptsLinesAtTheLimitAndRejectsLongerOnes() {
        val reader = BoundedLineReader(TrickleReader("12345\n123456\n", chunk = 3), 5)

        assertEquals("12345", reader.readLine())
        try {
            reader.readLine()
            fail("A line over the limit must be rejected")
        } catch (error: ProtocolException) {
            assertEquals("Message exceeds 5 characters", error.message)
        }
    }

    @Test
    fun rejectsAnUnterminatedLineOnceItPassesTheLimit() {
        val reader = BoundedLineReader(TrickleReader("x".repeat(20_000), chunk = 4_096), 10_000)

        try {
            reader.readLine()
            fail("An unterminated oversized line must be rejected")
        } catch (_: ProtocolException) {
        }
    }

    @Test
    fun keepsLinesThatSpanTheInternalBuffer() {
        val long = "y".repeat(20_000)
        val reader = BoundedLineReader(StringReader("$long\nend\n"), 50_000)

        assertEquals(long, reader.readLine())
        assertEquals("end", reader.readLine())
    }

    /** Delivers at most [chunk] characters per read, like a socket under load. */
    private class TrickleReader(text: String, private val chunk: Int) : Reader() {
        private val source = StringReader(text)

        override fun read(buffer: CharArray, offset: Int, length: Int): Int =
            source.read(buffer, offset, minOf(length, chunk))

        override fun close() = source.close()
    }
}
