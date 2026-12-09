package com.rohitvarma.foldbridge.transport

import java.io.Reader

/**
 * Reads newline-delimited protocol lines in bulk. Movement arrives as up to 1000 short lines a
 * second, so reading one character per call through a synchronized reader is avoided.
 * Carriage returns are dropped, and a line longer than [maxChars] is a protocol error.
 */
internal class BoundedLineReader(
    private val reader: Reader,
    private val maxChars: Int,
) {
    private val buffer = CharArray(8_192)
    private var position = 0
    private var limit = 0
    private val line = StringBuilder()

    /** Returns the next line without its terminator, or null at the end of the stream. */
    fun readLine(): String? {
        line.setLength(0)
        while (true) {
            if (position == limit) {
                val count = reader.read(buffer, 0, buffer.size)
                if (count == -1) return line.takeIf { it.isNotEmpty() }?.toString()
                position = 0
                limit = count
            }
            var index = position
            while (index < limit && buffer[index] != '\n') index++
            append(position, index)
            if (index < limit) {
                position = index + 1
                return line.toString()
            }
            position = limit
        }
    }

    private fun append(start: Int, end: Int) {
        var runStart = start
        for (index in start until end) {
            if (buffer[index] == '\r') {
                line.append(buffer, runStart, index - runStart)
                runStart = index + 1
            }
        }
        line.append(buffer, runStart, end - runStart)
        if (line.length > maxChars) throw ProtocolException("Message exceeds $maxChars characters")
    }
}
