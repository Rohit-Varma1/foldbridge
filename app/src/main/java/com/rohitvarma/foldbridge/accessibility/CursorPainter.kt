package com.rohitvarma.foldbridge.accessibility

import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path

/** Paints FoldBridge's blue arrow cursor, tip at the top-left, into a width × height box. */
internal class CursorPainter(density: Float) {
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.rgb(37, 99, 235)
        style = Paint.Style.FILL
    }
    private val outline = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.WHITE
        style = Paint.Style.STROKE
        strokeWidth = 1.8f * density
        strokeJoin = Paint.Join.ROUND
    }
    private val path = Path()

    fun draw(canvas: Canvas, width: Int, height: Int) {
        val scaleX = width / 40f
        val scaleY = height / 40f
        path.reset()
        path.moveTo(2f * scaleX, 1f * scaleY)
        path.lineTo(2f * scaleX, 31f * scaleY)
        path.lineTo(10f * scaleX, 24f * scaleY)
        path.lineTo(17f * scaleX, 38f * scaleY)
        path.lineTo(24f * scaleX, 34f * scaleY)
        path.lineTo(17f * scaleX, 21f * scaleY)
        path.lineTo(29f * scaleX, 21f * scaleY)
        path.close()
        canvas.drawPath(path, outline)
        canvas.drawPath(path, fill)
        canvas.drawPath(path, outline)
    }
}
