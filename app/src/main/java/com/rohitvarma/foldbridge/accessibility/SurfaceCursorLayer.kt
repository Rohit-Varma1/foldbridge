package com.rohitvarma.foldbridge.accessibility

import android.accessibilityservice.AccessibilityService
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.PorterDuff
import android.os.Build
import android.util.Log
import android.view.Display
import android.view.Surface
import android.view.SurfaceControl
import androidx.annotation.RequiresApi

/** The cursor surface as PointerOverlay uses it; only [SurfaceCursorLayer.create] makes one. */
internal interface CursorSurface {
    fun show(x: Float, y: Float): Boolean
    fun moveTo(x: Float, y: Float): Boolean
    fun hide(): Boolean
    fun release()
}

/**
 * Draws the cursor in a small surface that the Accessibility service attaches to the display's
 * overlay layer and stacks itself.
 *
 * Android stacks every service's overlay *windows* as one group, in the order the services
 * connected. When Gesture Control reconnects after FoldBridge (after an update, for example), all
 * of its windows, Visual Recents included, sit above FoldBridge's, and removing and re-adding our
 * window cannot change that. A surface attached with
 * [AccessibilityService.attachAccessibilityOverlayToDisplay] is ordered by its own layer, so the
 * highest layer keeps the cursor above every overlay window whichever service connected last.
 *
 * The surface has no input window, so taps sent under the cursor tip reach the app below. The
 * cursor is drawn once; moving it only changes the surface position.
 */
@RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
internal class SurfaceCursorLayer private constructor(
    private val service: AccessibilityService,
    private val surface: SurfaceControl,
    private val drawing: Surface,
) : CursorSurface {
    private val transaction = SurfaceControl.Transaction()
    private var attached = false
    private var visible = false
    private var released = false

    /** Shows the cursor with its tip at [x], [y]. Returns false if the surface cannot be used. */
    override fun show(x: Float, y: Float): Boolean {
        if (released) return false
        return try {
            if (!attached) {
                service.attachAccessibilityOverlayToDisplay(Display.DEFAULT_DISPLAY, surface)
                attached = true
            }
            transaction
                .setLayer(surface, Int.MAX_VALUE)
                .setPosition(surface, x, y)
                .setVisibility(surface, true)
                .apply()
            visible = true
            true
        } catch (error: RuntimeException) {
            Log.e(LOG_TAG, "Could not show the cursor surface", error)
            false
        }
    }

    /** Returns false if the surface could not be moved; the caller then stops using it. */
    override fun moveTo(x: Float, y: Float): Boolean {
        if (released) return false
        if (!visible) return true
        return runCatching { transaction.setPosition(surface, x, y).apply() }
            .onFailure { Log.w(LOG_TAG, "Could not move the cursor surface", it) }
            .isSuccess
    }

    /** Returns false if the surface could not be hidden; the caller then releases it. */
    override fun hide(): Boolean {
        if (released || !visible) return true
        visible = false
        return runCatching { transaction.setVisibility(surface, false).apply() }
            .onFailure { Log.w(LOG_TAG, "Could not hide the cursor surface", it) }
            .isSuccess
    }

    override fun release() {
        if (released) return
        released = true
        visible = false
        runCatching { transaction.reparent(surface, null).apply() }
        runCatching { drawing.release() }
        runCatching { surface.release() }
        runCatching { transaction.close() }
    }

    companion object {
        private const val LOG_TAG = "FoldBridge"

        /** Builds and paints the cursor surface; null means use the cursor window instead. */
        fun create(
            service: AccessibilityService,
            cursorSize: Int,
            density: Float,
        ): SurfaceCursorLayer? {
            var surface: SurfaceControl? = null
            var drawing: Surface? = null
            return try {
                val control = SurfaceControl.Builder()
                    .setName("FoldBridge cursor")
                    .setBufferSize(cursorSize, cursorSize)
                    .setFormat(PixelFormat.RGBA_8888)
                    .setOpaque(false)
                    .setHidden(true)
                    .build()
                surface = control
                // Kept for the cursor's lifetime so the posted frame always reaches the layer.
                val painted = Surface(control)
                drawing = painted
                val canvas = painted.lockHardwareCanvas()
                try {
                    canvas.drawColor(Color.TRANSPARENT, PorterDuff.Mode.CLEAR)
                    CursorPainter(density).draw(canvas, cursorSize, cursorSize)
                } finally {
                    painted.unlockCanvasAndPost(canvas)
                }
                SurfaceCursorLayer(service, control, painted)
            } catch (error: RuntimeException) {
                Log.w(LOG_TAG, "Cursor surface unavailable; using the cursor window", error)
                drawing?.let { runCatching { it.release() } }
                surface?.let { runCatching { it.release() } }
                null
            }
        }
    }
}
