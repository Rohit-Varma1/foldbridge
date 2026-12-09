package com.rohitvarma.foldbridge.accessibility

import android.accessibilityservice.AccessibilityService
import android.content.Context
import android.graphics.Canvas
import android.graphics.Point
import android.graphics.PixelFormat
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowManager
import android.view.accessibility.AccessibilityWindowInfo
import android.widget.FrameLayout
import com.rohitvarma.foldbridge.transport.EdgeDestination
import com.rohitvarma.foldbridge.transport.PointerInput
import com.rohitvarma.foldbridge.transport.PointerReadyResult
import com.rohitvarma.foldbridge.transport.MouseButton
import com.rohitvarma.foldbridge.transport.PointerEdge
import com.rohitvarma.foldbridge.transport.TouchScrollPhase
import kotlin.math.roundToInt
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

internal class PointerOverlay(private val service: AccessibilityService) : PointerInput, RecoverablePointer {
    private data class LayerSnapshot(
        val gestureControlLayers: Map<Int, Int>,
        val pointerLayer: Int?,
    )

    private val context: Context = service
    private val mainHandler = Handler(Looper.getMainLooper())
    private val windowManager = context.getSystemService(WindowManager::class.java)
    private val edgeDestinationOverlay = EdgeDestinationOverlay(context, windowManager)
    private val cursorSize = (40f * context.resources.displayMetrics.density).roundToInt()
    private val cursorEdgeVisibility =
        (12f * context.resources.displayMetrics.density).roundToInt().coerceAtLeast(1)
    private val cursorView = MouseCursorView(context)

    // The overlay window covers the display and never moves; only the cursor view slides inside
    // it. Moving a window per update costs a relayout and redraw, and makes the system report a
    // window change to every Accessibility service. A translation is a render property only.
    private val overlayRoot = FrameLayout(context).apply {
        addView(cursorView, FrameLayout.LayoutParams(cursorSize, cursorSize))
    }
    private val layoutParams = WindowManager.LayoutParams(
        WindowManager.LayoutParams.MATCH_PARENT,
        WindowManager.LayoutParams.MATCH_PARENT,
        WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
        WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
            WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE or
            WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
            WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
        PixelFormat.TRANSLUCENT,
    ).apply {
        gravity = Gravity.TOP or Gravity.START
        title = POINTER_WINDOW_TITLE
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
        } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
        }
    }

    // Android 14+: the cursor lives in its own top-layer surface (see SurfaceCursorLayer), so no
    // other service's overlay window can cover it. The window above is the fallback.
    private var surfaceCursor: CursorSurface? = null
    private var surfaceCursorUnavailable = Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE
    /** True while the cursor is drawn by [surfaceCursor] rather than the overlay window. */
    private var surfaceMode = false

    private var attached = false
    private val entrySequence = AtomicLong()
    private val layerReassertionState = PointerLayerReassertionState()
    @Volatile
    private var closed = false
    private val pointerPosition = PointerPosition()
    private var cachedWidth = 0
    private var cachedHeight = 0
    private val gestureDispatcher = PointerGestureDispatcher(
        service,
        mainHandler,
        context.resources.displayMetrics.density,
    )

    override fun onSessionStarted() {
        mainHandler.post {
            if (closed) return@post
            refreshDisplaySize()
            gestureDispatcher.reset()
            resetToCenter()
            hide()
        }
    }

    override fun moveBy(dx: Int, dy: Int) {
        mainHandler.post {
            if (closed) return@post
            val (width, height) = displaySize()
            val coordinates = pointerPosition.moveBy(dx, dy, width, height)
            PointerSessionMemory.moved(coordinates)
            showOrMove(coordinates)
            edgeDestinationOverlay.updatePointer(coordinates, width, height)
            gestureDispatcher.pointerMoved(coordinates, width, height)
        }
    }

    override fun enterAt(
        edge: PointerEdge,
        normalizedPosition: Double,
    ): PointerReadyResult = enterAt(edge, normalizedPosition, emptyList())

    override fun enterAt(
        edge: PointerEdge,
        normalizedPosition: Double,
        destinations: List<EdgeDestination>,
    ): PointerReadyResult {
        if (closed) return PointerReadyResult(false, "source=overlay;finish=closed")
        val entryId = entrySequence.incrementAndGet()
        val requestedAt = SystemClock.uptimeMillis()
        Log.i(LOG_TAG, "pointer_entry;entryId=$entryId;phase=received")
        fun report(result: PointerReadyResult): PointerReadyResult = result.copy(
            diagnostic = "${result.diagnostic};entryId=$entryId;" +
                "replyMs=${SystemClock.uptimeMillis() - requestedAt}",
        ).also {
            Log.i(LOG_TAG, "pointer_entry;phase=reply;${it.diagnostic}")
        }
        if (Looper.myLooper() == Looper.getMainLooper()) {
            return report(enterOnMainThread(edge, normalizedPosition, destinations, entryId, requestedAt))
        }

        val completed = CountDownLatch(1)
        val result = AtomicReference<PointerReadyResult>()
        mainHandler.post {
            try {
                result.set(
                    runCatching {
                        enterOnMainThread(edge, normalizedPosition, destinations, entryId, requestedAt)
                    }
                        .getOrElse {
                            Log.e(LOG_TAG, "Could not prepare pointer overlay", it)
                            PointerReadyResult(false, "source=overlay;finish=entry_exception")
                        },
                )
            } finally {
                completed.countDown()
            }
        }
        return report(if (completed.await(POINTER_READY_TIMEOUT_MS, TimeUnit.MILLISECONDS)) {
            result.get()
                ?: PointerReadyResult(false, "source=overlay;finish=missing_result")
        } else {
            PointerReadyResult(false, "source=overlay;finish=main_thread_timeout")
        })
    }

    override fun buttonDown(button: MouseButton) {
        mainHandler.post {
            if (closed) return@post
            val (width, height) = displaySize()
            gestureDispatcher.buttonDown(
                button,
                pointerPosition.clampTo(width, height),
            )
        }
    }

    override fun buttonUp(button: MouseButton) {
        mainHandler.post {
            if (closed) return@post
            val (width, height) = displaySize()
            gestureDispatcher.buttonUp(
                button,
                pointerPosition.clampTo(width, height),
                width,
                height,
                statusBarInset(),
            )
        }
    }

    override fun scrollBy(delta: Int) {
        mainHandler.post {
            if (closed) return@post
            val (width, height) = displaySize()
            gestureDispatcher.scrollBy(
                delta,
                pointerPosition.clampTo(width, height),
                width,
                height,
                scrollSafeInsets(),
            )
        }
    }

    override fun touchScroll(phase: TouchScrollPhase, dyDp: Double) {
        mainHandler.post {
            if (closed) return@post
            val (width, height) = displaySize()
            gestureDispatcher.touchScroll(
                phase, dyDp, pointerPosition.clampTo(width, height), width, height, scrollSafeInsets(),
            )
        }
    }

    override fun exit() {
        mainHandler.post {
            gestureDispatcher.reset()
            hide()
        }
    }

    override fun swipeHorizontally(direction: Int) {
        mainHandler.post {
            if (closed) return@post
            val (width, height) = displaySize()
            gestureDispatcher.swipeHorizontally(
                direction, pointerPosition.clampTo(width, height), width, height, scrollSafeInsets(),
            )
        }
    }

    override fun onSessionEnded() {
        mainHandler.post {
            gestureDispatcher.reset()
            hide()
        }
    }

    fun onConfigurationChanged() {
        mainHandler.post {
            if (closed) return@post
            refreshDisplaySize()
            val (width, height) = displaySize()
            val coordinates = pointerPosition.clampTo(width, height)
            if (attached) {
                PointerSessionMemory.moved(coordinates)
                updatePosition(coordinates)
            }
        }
    }

    /**
     * GestureControl may add Visual Recents asynchronously after accepting our ordered broadcast.
     * Watch its actual Accessibility windows for a bounded period and re-add this non-touchable
     * cursor after each newly attached window. Re-adding, unlike updateViewLayout, places the
     * pointer above the newer overlay without changing its coordinates or input behavior.
     */
    fun keepAboveGestureControlVisualRecents(
        windowsPresentBeforeRequest: Set<Int>,
    ) {
        mainHandler.post {
            if (closed || !attached) return@post
            startVisualRecentsLayerWatch(windowsPresentBeforeRequest)
        }
    }

    private fun startVisualRecentsLayerWatch(observedWindowIds: Set<Int>) {
        // The surface cursor is already above every overlay window; re-adding is for the window.
        if (closed || !attached || surfaceMode) return
        val token = layerReassertionState.beginVisualRecentsWatch()
        watchForGestureControlWindows(
            token = token,
            observedWindowIds = observedWindowIds,
            deadlineUptimeMillis = SystemClock.uptimeMillis() + VISUAL_RECENTS_WINDOW_WAIT_MS,
        )
    }

    /**
     * Visual Recents can be opened before the FoldBridge pointer enters the phone, or directly by
     * GestureControl instead of the FoldBridge navigation command. Window-change events therefore
     * guard the layer for the complete active pointer session, not only for one Recents request.
     */
    fun onGestureControlWindowsChanged() {
        mainHandler.post {
            scheduleLayerReassert("gesture_control_windows_changed")
        }
    }

    fun gestureControlOverlayWindowIds(): Set<Int> {
        return layerSnapshot().gestureControlLayers.keys
    }

    fun close() {
        closed = true
        cursorView.onNextDraw = null
        layerReassertionState.invalidate()
        gestureDispatcher.reset()
        mainHandler.removeCallbacksAndMessages(null)
        if (attached && !surfaceMode) {
            runCatching { windowManager.removeViewImmediate(overlayRoot) }
                .onFailure { Log.w(LOG_TAG, "Could not remove pointer overlay", it) }
        }
        surfaceCursor?.release()
        surfaceCursor = null
        surfaceMode = false
        attached = false
        edgeDestinationOverlay.close()
    }

    override fun resumeControl(
        coordinates: PointerCoordinates?,
        destinations: List<EdgeDestination>,
    ) {
        mainHandler.post {
            if (closed) return@post
            refreshDisplaySize()
            val (width, height) = displaySize()
            val resumed = coordinates
                ?.let { pointerPosition.moveTo(it, width, height) }
                ?: pointerPosition.center(width, height)
            edgeDestinationOverlay.show(destinations, resumed, width, height)
            showOrMove(resumed)
            Log.i(
                LOG_TAG,
                "pointer_entry;phase=resumed_after_accessibility_restart;x=${resumed.x};y=${resumed.y}",
            )
        }
    }

    private fun resetToCenter() {
        val (width, height) = displaySize()
        pointerPosition.center(width, height)
    }

    private fun enterOnMainThread(
        edge: PointerEdge,
        normalizedPosition: Double,
        destinations: List<EdgeDestination>,
        entryId: Long,
        requestedAt: Long,
    ): PointerReadyResult {
        if (closed) return PointerReadyResult(false, "source=overlay;finish=closed")
        val prepareStartedAt = SystemClock.uptimeMillis()
        // A fold, unfold or rotation may have happened since the last entry.
        refreshDisplaySize()
        val (width, height) = displaySize()
        val coordinates = pointerPosition.enterAt(edge, normalizedPosition, width, height)
        PointerSessionMemory.moved(coordinates)
        edgeDestinationOverlay.show(destinations, coordinates, width, height)
        val shown = showOrMove(coordinates)
        val attachedAt = SystemClock.uptimeMillis()
        val result = if (shown) {
            val reportShown: () -> Unit = {
                Log.i(
                    LOG_TAG,
                    "pointer_entry;entryId=$entryId;phase=first_draw;cursor=${cursorKind()};" +
                        "elapsedMs=${SystemClock.uptimeMillis() - requestedAt}",
                )
            }
            if (surfaceMode) {
                // The surface was painted once when it was made; showing it is one transaction.
                reportShown()
            } else {
                cursorView.onNextDraw = reportShown
                cursorView.invalidate()
            }
            val gestureControlWindowIds =
                if (surfaceMode) emptySet() else gestureControlOverlayWindowIds()
            if (gestureControlWindowIds.isNotEmpty()) {
                startVisualRecentsLayerWatch(gestureControlWindowIds)
            }
            PointerReadyResult(true, "source=overlay;finish=attached;cursor=${cursorKind()}")
        } else {
            edgeDestinationOverlay.hide()
            PointerReadyResult(false, "source=overlay;finish=attach_failed")
        }
        val preparedAt = SystemClock.uptimeMillis()
        return result.copy(
            diagnostic = "${result.diagnostic};queueMs=${prepareStartedAt - requestedAt};" +
                "attachMs=${attachedAt - prepareStartedAt};layersMs=${preparedAt - attachedAt}",
        ).also {
            Log.i(LOG_TAG, "pointer_entry;entryId=$entryId;phase=prepared;${it.diagnostic}")
        }
    }

    private fun showOrMove(coordinates: PointerCoordinates): Boolean {
        if (attached) {
            placeCursor(coordinates)
            if (attached) return true
            // The surface stopped working mid-session; carry on with the window cursor below.
        }
        if (showSurfaceCursor(coordinates)) return true

        // Window path: surfaceMode is false here, so this positions the window's cursor view.
        placeCursor(coordinates)
        return try {
            windowManager.addView(overlayRoot, layoutParams)
            attached = true
            true
        } catch (error: RuntimeException) {
            Log.e(LOG_TAG, "Could not show pointer overlay", error)
            false
        }
    }

    private fun showSurfaceCursor(coordinates: PointerCoordinates): Boolean {
        val layer = surfaceCursorOrNull() ?: return false
        val (x, y) = cursorTip(coordinates)
        if (!layer.show(x, y)) {
            dropSurfaceCursor()
            return false
        }
        surfaceMode = true
        attached = true
        return true
    }

    private fun surfaceCursorOrNull(): CursorSurface? {
        if (surfaceCursorUnavailable || Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            return null
        }
        surfaceCursor?.let { return it }
        val created = SurfaceCursorLayer.create(
            service,
            cursorSize,
            context.resources.displayMetrics.density,
        )
        if (created == null) surfaceCursorUnavailable = true
        surfaceCursor = created
        return created
    }

    private fun dropSurfaceCursor() {
        surfaceCursorUnavailable = true
        surfaceCursor?.release()
        surfaceCursor = null
        surfaceMode = false
    }

    private fun cursorKind(): String = if (surfaceMode) "surface" else "window"

    private fun watchForGestureControlWindows(
        token: PointerLayerGuardToken,
        observedWindowIds: Set<Int>,
        deadlineUptimeMillis: Long,
    ) {
        if (
            closed ||
            !attached ||
            !layerReassertionState.isVisualRecentsWatchCurrent(token)
        ) return

        val layerSnapshot = layerSnapshot()
        val currentWindowIds = layerSnapshot.gestureControlLayers.keys
        val foundNewWindow = PointerOverlayLayerPolicy.hasNewWindow(
            previouslyObservedWindowIds = observedWindowIds,
            currentWindowIds = currentWindowIds,
        )
        val pointerIsBehind = PointerOverlayLayerPolicy.isPointerBehindGestureControl(
            pointerLayer = layerSnapshot.pointerLayer,
            gestureControlLayers = layerSnapshot.gestureControlLayers.values,
        )
        if (foundNewWindow || pointerIsBehind) {
            reassertAttachedLayer(
                if (pointerIsBehind) {
                    "gesture_control_above_pointer"
                } else {
                    "gesture_control_window_added"
                },
            )
        }
        val now = SystemClock.uptimeMillis()
        if (now >= deadlineUptimeMillis) {
            // GestureControl can promote an existing window without assigning it a new ID. The
            // final reassert is therefore unconditional, even if an earlier addition was seen.
            reassertAttachedLayer("visual_recents_settled")
            return
        }

        mainHandler.postDelayed(
            {
                watchForGestureControlWindows(
                    token = token,
                    observedWindowIds = observedWindowIds + currentWindowIds,
                    deadlineUptimeMillis = deadlineUptimeMillis,
                )
            },
            VISUAL_RECENTS_WINDOW_POLL_MS,
        )
    }

    private fun reassertAttachedLayer(reason: String): Boolean {
        if (closed || !attached || surfaceMode) return false
        val (width, height) = displaySize()
        placeCursor(pointerPosition.clampTo(width, height))
        val removed = runCatching { windowManager.removeViewImmediate(overlayRoot) }
            .onFailure { Log.w(LOG_TAG, "Could not detach pointer for layer reassertion", it) }
            .isSuccess
        if (!removed) return false

        attached = false
        edgeDestinationOverlay.reassert()
        return runCatching {
            windowManager.addView(overlayRoot, layoutParams)
            attached = true
            val (width, height) = displaySize()
            edgeDestinationOverlay.updatePointer(
                pointerPosition.clampTo(width, height),
                width,
                height,
            )
            Log.d(LOG_TAG, "Pointer layer reasserted: source=$reason")
        }.onFailure { Log.e(LOG_TAG, "Could not restore pointer after layer reassertion", it) }
            .isSuccess
    }

    private fun scheduleLayerReassert(reason: String) {
        if (closed || !attached || surfaceMode) return
        val token = layerReassertionState.scheduleEventReassert()
        mainHandler.postDelayed(
            {
                if (
                    closed ||
                    !attached ||
                    !layerReassertionState.isEventReassertCurrent(token)
                ) return@postDelayed
                reassertAttachedLayer(reason)
            },
            GESTURE_CONTROL_LAYER_SETTLE_MS,
        )
    }

    private fun updatePosition(coordinates: PointerCoordinates) {
        // Shows the window cursor instead if the surface stops working while moving.
        showOrMove(coordinates)
        val (width, height) = displaySize()
        edgeDestinationOverlay.updatePointer(coordinates, width, height)
    }

    /**
     * Moves the surface cursor, or slides the cursor inside the stationary overlay window; either
     * way nothing is relaid out.
     */
    private fun placeCursor(coordinates: PointerCoordinates) {
        val (x, y) = cursorTip(coordinates)
        if (surfaceMode) {
            if (surfaceCursor?.moveTo(x, y) != true) {
                // Fall back to the window cursor; the next show puts it where this one was.
                Log.w(LOG_TAG, "Cursor surface stopped moving; switching to the cursor window")
                dropSurfaceCursor()
                attached = false
            }
            return
        }
        cursorView.translationX = x
        cursorView.translationY = y
    }

    /** Where the cursor's tip is drawn, keeping a sliver of it on screen at the edges. */
    private fun cursorTip(coordinates: PointerCoordinates): Pair<Float, Float> {
        val (width, height) = displaySize()
        return coordinates.x.coerceIn(
            0,
            (width - cursorEdgeVisibility).coerceAtLeast(0),
        ).toFloat() to coordinates.y.coerceIn(
            0,
            (height - cursorEdgeVisibility).coerceAtLeast(0),
        ).toFloat()
    }

    private fun layerSnapshot(): LayerSnapshot {
        if (closed) return LayerSnapshot(emptyMap(), null)
        val gestureControlLayers = linkedMapOf<Int, Int>()
        var pointerLayer: Int? = null
        service.windows.forEach { window ->
            if (window.title?.toString() == POINTER_WINDOW_TITLE) {
                pointerLayer = window.layer
            }
            val packageName = runCatching { window.root?.packageName?.toString() }.getOrNull()
            if (
                PointerOverlayLayerPolicy.isGestureControlAccessibilityOverlay(
                    isAccessibilityOverlay =
                        window.type == AccessibilityWindowInfo.TYPE_ACCESSIBILITY_OVERLAY,
                    packageName = packageName,
                )
            ) {
                gestureControlLayers[window.id] = window.layer
            }
        }
        return LayerSnapshot(gestureControlLayers, pointerLayer)
    }

    private fun hide() {
        cursorView.onNextDraw = null
        layerReassertionState.invalidate()
        if (attached) {
            if (surfaceMode) {
                if (surfaceCursor?.hide() != true) dropSurfaceCursor()
            } else {
                runCatching { windowManager.removeViewImmediate(overlayRoot) }
                    .onFailure { Log.w(LOG_TAG, "Could not remove pointer overlay", it) }
            }
        }
        attached = false
        edgeDestinationOverlay.hide()
    }

    private fun displaySize(): Pair<Int, Int> {
        if (cachedWidth <= 0 || cachedHeight <= 0) refreshDisplaySize()
        return cachedWidth to cachedHeight
    }

    @Suppress("DEPRECATION")
    private fun refreshDisplaySize() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bounds = windowManager.currentWindowMetrics.bounds
            cachedWidth = bounds.width().coerceAtLeast(1)
            cachedHeight = bounds.height().coerceAtLeast(1)
            return
        }

        val size = Point()
        windowManager.defaultDisplay.getRealSize(size)
        cachedWidth = size.x.coerceAtLeast(1)
        cachedHeight = size.y.coerceAtLeast(1)
    }

    private fun scrollSafeInsets(): ScrollSafeInsets {
        val margin = (24f * context.resources.displayMetrics.density).roundToInt()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val insets = windowManager.currentWindowMetrics.windowInsets.getInsetsIgnoringVisibility(
                WindowInsets.Type.systemBars() or WindowInsets.Type.systemGestures(),
            )
            return ScrollSafeInsets(
                left = insets.left + margin,
                top = insets.top + margin,
                right = insets.right + margin,
                bottom = insets.bottom + margin,
            )
        }

        return ScrollSafeInsets(
            left = margin,
            top = margin * 2,
            right = margin,
            bottom = margin * 2,
        )
    }

    private fun statusBarInset(): Int {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            return windowManager.currentWindowMetrics.windowInsets
                .getInsetsIgnoringVisibility(WindowInsets.Type.statusBars())
                .top
                .coerceAtLeast(0)
        }

        val resourceId = context.resources.getIdentifier("status_bar_height", "dimen", "android")
        return if (resourceId != 0) {
            context.resources.getDimensionPixelSize(resourceId).coerceAtLeast(0)
        } else {
            0
        }
    }

    private class MouseCursorView(context: Context) : View(context) {
        var onNextDraw: (() -> Unit)? = null
        private val painter = CursorPainter(resources.displayMetrics.density)

        override fun onDraw(canvas: Canvas) {
            super.onDraw(canvas)
            painter.draw(canvas, width, height)
            onNextDraw?.let { reportDraw ->
                onNextDraw = null
                reportDraw()
            }
        }
    }

    companion object {
        private const val LOG_TAG = "FoldBridge"
        private const val POINTER_WINDOW_TITLE = "FoldBridge pointer"
        private const val POINTER_READY_TIMEOUT_MS = 1_000L
        private const val VISUAL_RECENTS_WINDOW_POLL_MS = 50L
        private const val VISUAL_RECENTS_WINDOW_WAIT_MS = 2_000L
        private const val GESTURE_CONTROL_LAYER_SETTLE_MS = 120L
    }
}
