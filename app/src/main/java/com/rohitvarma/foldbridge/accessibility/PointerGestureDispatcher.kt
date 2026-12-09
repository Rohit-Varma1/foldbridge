package com.rohitvarma.foldbridge.accessibility

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.graphics.Rect
import android.os.Build
import android.os.Handler
import android.util.Log
import android.view.ViewConfiguration
import android.view.accessibility.AccessibilityWindowInfo
import android.view.accessibility.AccessibilityNodeInfo
import androidx.annotation.RequiresApi
import com.rohitvarma.foldbridge.transport.MouseButton
import com.rohitvarma.foldbridge.transport.TouchScrollPhase
import java.util.ArrayDeque
import kotlin.math.roundToInt

internal class PointerGestureDispatcher(
    private val service: AccessibilityService,
    private val mainHandler: Handler,
    private val density: Float,
    private val dispatchGesture: (
        GestureDescription,
        AccessibilityService.GestureResultCallback,
        Handler,
    ) -> Boolean = service::dispatchGesture,
) {
    private val pressedButtons = mutableSetOf<MouseButton>()
    private val pressStarts = mutableMapOf<MouseButton, PointerCoordinates>()
    private val queue = ArrayDeque<GestureCommand>()
    private var gestureInFlight = false
    private var dragGestureInFlight = false
    private var dragFinalInFlight = false
    private var activeDrag: ActiveDrag? = null
    private var scrollTouch: ScrollTouch? = null

    fun buttonDown(button: MouseButton, coordinates: PointerCoordinates) {
        pressedButtons.add(button)
        pressStarts[button] = coordinates
    }

    fun pointerMoved(
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
    ) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        if (MouseButton.LEFT !in pressedButtons) return

        val drag = activeDrag ?: run {
            val start = pressStarts[MouseButton.LEFT] ?: return
            if (!isDrag(start, coordinates)) return
            ActiveDrag(
                last = clamp(start, width, height),
                width = width,
                height = height,
                needsSelectionLongPress = isTextAt(start),
            ).also { activeDrag = it }
        }
        drag.pending = clamp(coordinates, drag.width, drag.height)
        dispatchNext()
    }

    fun buttonUp(
        button: MouseButton,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        statusBarInset: Int,
    ) {
        if (!pressedButtons.remove(button)) return
        val start = pressStarts.remove(button) ?: coordinates
        val end = coordinates
        when (button) {
            MouseButton.LEFT -> {
                val drag = activeDrag
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && drag != null) {
                    drag.pending = clamp(end, drag.width, drag.height)
                    drag.released = true
                    dispatchNext()
                } else if (isDrag(start, end)) {
                    enqueue(GestureCommand.Drag(start, end, width, height))
                } else if (
                    PointerGestureGeometry.isStatusBarClick(
                        coordinates,
                        width,
                        height,
                        statusBarInset,
                    ) && service.performGlobalAction(AccessibilityService.GLOBAL_ACTION_NOTIFICATIONS)
                ) {
                    Unit
                } else if (clickProtectedSystemControlAt(coordinates)) {
                    Unit
                } else {
                    enqueue(
                        GestureCommand.Press(
                            coordinates,
                            width,
                            height,
                            ViewConfiguration.getTapTimeout().toLong(),
                        ),
                    )
                }
            }

            MouseButton.RIGHT -> enqueue(
                GestureCommand.Press(
                    coordinates,
                    width,
                    height,
                    ViewConfiguration.getLongPressTimeout().toLong() + 100L,
                ),
            )

            MouseButton.MIDDLE -> Unit
        }
    }

    fun scrollBy(
        delta: Int,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        safeInsets: ScrollSafeInsets,
    ) {
        if (delta == 0 || width <= 1 || height <= 1) return
        val last = queue.peekLast()
        if (last is GestureCommand.Scroll) {
            queue.removeLast()
            val combinedDelta = (last.delta.toLong() + delta)
                .coerceIn(Int.MIN_VALUE.toLong(), Int.MAX_VALUE.toLong())
                .toInt()
            // Opposite wheel events can cancel while an earlier gesture is in flight.
            if (combinedDelta != 0) {
                queue.addLast(
                    last.copy(
                        delta = combinedDelta,
                        coordinates = coordinates,
                        width = width,
                        height = height,
                        safeInsets = safeInsets,
                    ),
                )
            }
        } else {
            queue.addLast(GestureCommand.Scroll(delta, coordinates, width, height, safeInsets))
        }
        dispatchNext()
    }

    /**
     * Trackpad scrolling as one finger-like touch: down on the first movement, follows every
     * movement, and lifts when the fingers leave the trackpad, so Android sees a real swipe with
     * its real speed (a slow drag no longer flicks past a reel). Needs continued strokes
     * (Android 8); older phones get the discrete scroll instead.
     */
    fun touchScroll(
        phase: TouchScrollPhase,
        dyDp: Double,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        safeInsets: ScrollSafeInsets,
    ) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) {
            if (phase == TouchScrollPhase.MOVE && dyDp != 0.0) {
                scrollBy((dyDp * LEGACY_UNITS_PER_DP).toInt(), coordinates, width, height, safeInsets)
            }
            return
        }
        when (phase) {
            TouchScrollPhase.BEGIN -> {
                endScrollTouch()
                scrollTouch = ScrollTouch(coordinates, width, height, safeInsets)
            }

            TouchScrollPhase.MOVE -> {
                if (dyDp == 0.0) return
                // A held mouse button owns the touch; never start a second one.
                if (MouseButton.LEFT in pressedButtons) return
                val touch = scrollTouch ?: ScrollTouch(coordinates, width, height, safeInsets)
                    .also { scrollTouch = it }
                // Android cancelled the touch (for example a system gesture took over): stop here
                // rather than starting a second touch mid-scroll.
                if (touch.drag != null && activeDrag !== touch.drag) return
                val dyPx = dyDp * density
                val drag = touch.drag ?: run {
                    if (activeDrag != null) return
                    val start = PointerGestureGeometry.touchScrollStart(
                        touch.coordinates, dyPx, touch.width, touch.height, touch.safeInsets,
                    ) ?: return
                    touch.y = start.y.toDouble()
                    ActiveDrag(last = start, width = touch.width, height = touch.height)
                        .also {
                            touch.drag = it
                            activeDrag = it
                        }
                }
                touch.y = PointerGestureGeometry.touchScrollNextY(
                    touch.y, dyPx, touch.width, touch.height, touch.safeInsets,
                )
                drag.pending = PointerCoordinates(drag.last.x, touch.y.roundToInt())
                dispatchNext()
            }

            TouchScrollPhase.END -> endScrollTouch()
        }
    }

    private fun endScrollTouch() {
        val drag = scrollTouch?.drag
        scrollTouch = null
        if (drag != null && activeDrag === drag && !drag.released) {
            drag.released = true
            dispatchNext()
        }
    }

    fun reset() {
        scrollTouch = null
        pressedButtons.clear()
        pressStarts.clear()
        queue.clear()
        activeDrag?.let { drag ->
            drag.pending = drag.pending ?: drag.last
            drag.released = true
            dispatchNext()
        }
    }

    fun swipeHorizontally(
        direction: Int,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
        safeInsets: ScrollSafeInsets,
    ) {
        val line = PointerGestureGeometry.horizontalSwipeLine(direction, coordinates, width, height, safeInsets)
            ?: return
        enqueue(GestureCommand.HorizontalSwipe(line))
    }

    private fun enqueue(command: GestureCommand) {
        queue.addLast(command)
        dispatchNext()
    }

    private fun dispatchNext() {
        if (gestureInFlight) return

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            activeDrag?.let { drag ->
                if (dispatchDragSegment(drag)) return
                if (activeDrag === drag) return
            }
        }

        val gesture = nextGesture() ?: return

        gestureInFlight = true
        dragGestureInFlight = false
        dragFinalInFlight = false
        val accepted = dispatchGesture(
            gesture,
            object : AccessibilityService.GestureResultCallback() {
                override fun onCompleted(gestureDescription: GestureDescription?) {
                    finishGesture(cancelled = false)
                }

                override fun onCancelled(gestureDescription: GestureDescription?) {
                    finishGesture(cancelled = true)
                }
            },
            mainHandler,
        )
        if (!accepted) finishGesture(cancelled = true)
    }

    private fun nextGesture(): GestureDescription? {
        while (true) {
            val command = queue.pollFirst() ?: return null
            val gesture = when (command) {
                is GestureCommand.Press -> pressGesture(command)
                is GestureCommand.Drag -> dragGesture(command)
                is GestureCommand.Scroll -> scrollGesture(command)
                is GestureCommand.HorizontalSwipe -> horizontalSwipeGesture(command.line)
            }
            // Insets can leave no usable swipe area. Keep draining so a skipped scroll
            // neither crashes the service nor strands the click/drag behind it.
            if (gesture != null) return gesture
        }
    }

    @RequiresApi(Build.VERSION_CODES.O)
    private fun dispatchDragSegment(drag: ActiveDrag): Boolean {
        if (drag.stroke == null && drag.needsSelectionLongPress) {
            drag.needsSelectionLongPress = false
            val path = Path().apply {
                moveTo(drag.last.x.toFloat(), drag.last.y.toFloat())
            }
            val stroke = GestureDescription.StrokeDescription(
                path,
                0,
                ViewConfiguration.getLongPressTimeout().toLong() + SELECTION_HOLD_EXTRA_MS,
                true,
            )
            drag.stroke = stroke
            return dispatchDragStroke(stroke, finalStroke = false)
        }

        val end = drag.pending ?: if (drag.released) drag.last else return false
        if (end == drag.last && !drag.released && drag.stroke != null) return false

        val path = Path().apply {
            moveTo(drag.last.x.toFloat(), drag.last.y.toFloat())
            if (end != drag.last) lineTo(end.x.toFloat(), end.y.toFloat())
        }
        val willContinue = !drag.released
        val duration = if (end == drag.last) DRAG_RELEASE_DURATION_MS else DRAG_SEGMENT_DURATION_MS
        val stroke = drag.stroke?.continueStroke(path, 0, duration, willContinue)
            ?: GestureDescription.StrokeDescription(path, 0, duration, willContinue)

        drag.stroke = stroke
        drag.last = end
        drag.pending = null
        return dispatchDragStroke(stroke, finalStroke = !willContinue)
    }

    private fun dispatchDragStroke(
        stroke: GestureDescription.StrokeDescription,
        finalStroke: Boolean,
    ): Boolean {
        gestureInFlight = true
        dragGestureInFlight = true
        dragFinalInFlight = finalStroke
        val accepted = dispatchGesture(
            GestureDescription.Builder().addStroke(stroke).build(),
            object : AccessibilityService.GestureResultCallback() {
                override fun onCompleted(gestureDescription: GestureDescription?) {
                    finishGesture(cancelled = false)
                }

                override fun onCancelled(gestureDescription: GestureDescription?) {
                    finishGesture(cancelled = true)
                }
            },
            mainHandler,
        )
        if (!accepted) finishGesture(cancelled = true)
        return true
    }

    private fun finishGesture(cancelled: Boolean) {
        val completedDrag = dragGestureInFlight
        val completedFinalDrag = dragFinalInFlight
        gestureInFlight = false
        dragGestureInFlight = false
        dragFinalInFlight = false
        if (completedDrag && (cancelled || completedFinalDrag)) {
            activeDrag = null
        }
        mainHandler.post(::dispatchNext)
    }

    private fun isDrag(start: PointerCoordinates, end: PointerCoordinates): Boolean {
        val minimumDragDistance = MINIMUM_DRAG_DISTANCE_DP * density
        val dx = (end.x - start.x).toDouble()
        val dy = (end.y - start.y).toDouble()
        return dx * dx + dy * dy >= minimumDragDistance * minimumDragDistance
    }

    private fun clamp(
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
    ) = PointerCoordinates(
        coordinates.x.coerceIn(0, width.coerceAtLeast(1) - 1),
        coordinates.y.coerceIn(0, height.coerceAtLeast(1) - 1),
    )

    private fun isTextAt(coordinates: PointerCoordinates): Boolean {
        val roots = mutableListOf<AccessibilityNodeInfo>()
        val windowIds = mutableSetOf<Int>()
        service.windows.forEach { window ->
            val root = window.root ?: return@forEach
            if (windowIds.add(root.windowId)) roots.add(root)
        }
        service.rootInActiveWindow?.let { root ->
            if (windowIds.add(root.windowId)) roots.add(root)
        }

        val bounds = Rect()
        var textAtPointer = false
        val nodes = ArrayDeque<AccessibilityNodeInfo>()
        roots.forEach(nodes::addLast)
        while (nodes.isNotEmpty()) {
            val node = nodes.removeFirst()
            node.getBoundsInScreen(bounds)
            val hasSelection = node.textSelectionStart >= 0 &&
                node.textSelectionEnd > node.textSelectionStart
            val label = node.text?.toString() ?: node.contentDescription?.toString()
            val isVisibleCopyAction = label?.let { value ->
                value.equals("copy", ignoreCase = true) ||
                    value.equals("cut", ignoreCase = true) ||
                    value.equals("select all", ignoreCase = true)
            } == true &&
                node.isVisibleToUser &&
                node.actionList.any { it.id == AccessibilityNodeInfo.ACTION_CLICK }
            if (
                isVisibleCopyAction ||
                (hasSelection && node.isVisibleToUser && bounds.contains(coordinates.x, coordinates.y))
            ) return false

            if (
                node.isVisibleToUser &&
                bounds.contains(coordinates.x, coordinates.y) &&
                !node.text.isNullOrBlank()
            ) textAtPointer = true
            for (index in 0 until node.childCount) {
                node.getChild(index)?.let(nodes::addLast)
            }
        }
        return textAtPointer
    }

    /**
     * Android deliberately protects installer, permission, and other system confirmation UI
     * from overlay-style touch injection. Prefer the control's standard Accessibility click
     * action only on those surfaces, then retain the existing coordinate gesture as fallback.
     * Ordinary application taps never take this path, keeping their accepted behavior stable.
     */
    private fun clickProtectedSystemControlAt(coordinates: PointerCoordinates): Boolean {
        val interactiveWindows = service.windows
        val activeRoot = service.rootInActiveWindow
        if (activeRoot != null) {
            val activeWindow = interactiveWindows.firstOrNull { it.id == activeRoot.windowId }
            val isProtectedSurface = shouldPreferSystemNodeClick(
                isSystemWindow = activeWindow?.type == AccessibilityWindowInfo.TYPE_SYSTEM,
                packageName = activeRoot.packageName?.toString(),
            )
            if (!isProtectedSurface) return false
            return clickBestNodeAt(activeRoot, coordinates)
        }

        val topWindow = interactiveWindows
            .asSequence()
            .filter { it.type != AccessibilityWindowInfo.TYPE_ACCESSIBILITY_OVERLAY }
            .sortedByDescending { it.layer }
            .mapNotNull { window -> window.root?.let { root -> window to root } }
            .firstOrNull { (_, root) -> root.contains(coordinates) }
            ?: return false
        val (window, root) = topWindow
        if (
            !shouldPreferSystemNodeClick(
                isSystemWindow = window.type == AccessibilityWindowInfo.TYPE_SYSTEM,
                packageName = root.packageName?.toString(),
            )
        ) return false
        return clickBestNodeAt(root, coordinates)
    }

    private fun clickBestNodeAt(
        root: AccessibilityNodeInfo,
        coordinates: PointerCoordinates,
    ): Boolean {
        val nodes = ArrayDeque<NodeAtDepth>()
        nodes.addLast(NodeAtDepth(root, depth = 0))
        val bounds = Rect()
        var bestNode: AccessibilityNodeInfo? = null
        var bestRank: SystemClickTargetRank? = null

        while (nodes.isNotEmpty()) {
            val (node, depth) = nodes.removeFirst()
            node.getBoundsInScreen(bounds)
            if (
                node.isVisibleToUser &&
                node.isEnabled &&
                bounds.contains(coordinates.x, coordinates.y) &&
                node.actionList.any { it.id == AccessibilityNodeInfo.ACTION_CLICK }
            ) {
                val width = (bounds.right - bounds.left).coerceAtLeast(1).toLong()
                val height = (bounds.bottom - bounds.top).coerceAtLeast(1).toLong()
                val rank = SystemClickTargetRank(depth, width * height)
                if (rank.isPreferredOver(bestRank)) {
                    bestNode = node
                    bestRank = rank
                }
            }
            for (index in 0 until node.childCount) {
                node.getChild(index)?.let { child ->
                    nodes.addLast(NodeAtDepth(child, depth + 1))
                }
            }
        }

        val target = bestNode ?: run {
            Log.d(LOG_TAG, "pointer click: protected surface has no clickable node at pointer")
            return false
        }
        val accepted = runCatching {
            target.performAction(AccessibilityNodeInfo.ACTION_CLICK)
        }.getOrDefault(false)
        Log.d(
            LOG_TAG,
            if (accepted) {
                "pointer click: protected surface handled by accessibility action"
            } else {
                "pointer click: protected surface rejected accessibility action; using gesture"
            },
        )
        return accepted
    }

    private fun AccessibilityNodeInfo.contains(coordinates: PointerCoordinates): Boolean {
        val bounds = Rect()
        getBoundsInScreen(bounds)
        return isVisibleToUser && bounds.contains(coordinates.x, coordinates.y)
    }

    private fun pressGesture(command: GestureCommand.Press): GestureDescription {
        val x = command.coordinates.x.coerceIn(0, command.width.coerceAtLeast(1) - 1).toFloat()
        val y = command.coordinates.y.coerceIn(0, command.height.coerceAtLeast(1) - 1).toFloat()
        val path = Path().apply { moveTo(x, y) }
        return GestureDescription.Builder()
            .addStroke(GestureDescription.StrokeDescription(path, 0, command.durationMs))
            .build()
    }

    private fun scrollGesture(command: GestureCommand.Scroll): GestureDescription? {
        val line = PointerGestureGeometry.scrollLine(
            command.delta,
            command.coordinates,
            command.width,
            command.height,
            density,
            command.safeInsets,
        ) ?: return null

        val path = Path().apply {
            moveTo(line.x.toFloat(), line.startY.toFloat())
            lineTo(line.x.toFloat(), line.endY.toFloat())
        }
        return GestureDescription.Builder()
            .addStroke(GestureDescription.StrokeDescription(path, 0, SCROLL_DURATION_MS))
            .build()
    }

    private fun dragGesture(command: GestureCommand.Drag): GestureDescription {
        val maximumX = command.width.coerceAtLeast(1) - 1
        val maximumY = command.height.coerceAtLeast(1) - 1
        val path = Path().apply {
            moveTo(
                command.start.x.coerceIn(0, maximumX).toFloat(),
                command.start.y.coerceIn(0, maximumY).toFloat(),
            )
            lineTo(
                command.end.x.coerceIn(0, maximumX).toFloat(),
                command.end.y.coerceIn(0, maximumY).toFloat(),
            )
        }
        return GestureDescription.Builder()
            .addStroke(GestureDescription.StrokeDescription(path, 0, DRAG_DURATION_MS))
            .build()
    }

    private fun horizontalSwipeGesture(line: HorizontalSwipeLine): GestureDescription {
        val path = Path().apply {
            moveTo(line.startX.toFloat(), line.y.toFloat())
            lineTo(line.endX.toFloat(), line.y.toFloat())
        }
        return GestureDescription.Builder()
            .addStroke(GestureDescription.StrokeDescription(path, 0, 120L))
            .build()
    }

    private sealed interface GestureCommand {
        data class HorizontalSwipe(val line: HorizontalSwipeLine) : GestureCommand
        data class Press(
            val coordinates: PointerCoordinates,
            val width: Int,
            val height: Int,
            val durationMs: Long,
        ) : GestureCommand

        data class Drag(
            val start: PointerCoordinates,
            val end: PointerCoordinates,
            val width: Int,
            val height: Int,
        ) : GestureCommand

        data class Scroll(
            val delta: Int,
            val coordinates: PointerCoordinates,
            val width: Int,
            val height: Int,
            val safeInsets: ScrollSafeInsets,
        ) : GestureCommand
    }

    private data class ActiveDrag(
        var last: PointerCoordinates,
        val width: Int,
        val height: Int,
        var pending: PointerCoordinates? = null,
        var stroke: GestureDescription.StrokeDescription? = null,
        var released: Boolean = false,
        var needsSelectionLongPress: Boolean = false,
    )

    private class ScrollTouch(
        val coordinates: PointerCoordinates,
        val width: Int,
        val height: Int,
        val safeInsets: ScrollSafeInsets,
    ) {
        var drag: ActiveDrag? = null
        var y = 0.0
    }

    private data class NodeAtDepth(
        val node: AccessibilityNodeInfo,
        val depth: Int,
    )

    companion object {
        private const val LOG_TAG = "FoldBridge"
        private const val MINIMUM_DRAG_DISTANCE_DP = 3f
        private const val DRAG_DURATION_MS = 280L
        private const val DRAG_SEGMENT_DURATION_MS = 24L
        private const val DRAG_RELEASE_DURATION_MS = 1L
        private const val SELECTION_HOLD_EXTRA_MS = 100L
        private const val SCROLL_DURATION_MS = 180L
        private const val LEGACY_UNITS_PER_DP = 1.2
    }
}
