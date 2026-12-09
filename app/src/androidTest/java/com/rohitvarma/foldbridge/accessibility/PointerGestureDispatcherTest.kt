package com.rohitvarma.foldbridge.accessibility

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.PathMeasure
import android.os.Handler
import android.os.Looper
import android.view.accessibility.AccessibilityEvent
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.rohitvarma.foldbridge.transport.MouseButton
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class PointerGestureDispatcherTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()

    @Test
    fun horizontalSwipePreservesRowAndQueueOrder() {
        val harness = Harness()
        instrumentation.runOnMainSync {
            harness.scroll(120)
            harness.horizontal(-1)
            harness.rightClick()
            harness.complete(0)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(2, harness.sent.size)
            val stroke = harness.sent[1].getStroke(0)
            val measure = PathMeasure(stroke.path, false)
            val start = FloatArray(2)
            val end = FloatArray(2)
            measure.getPosTan(0f, start, null)
            measure.getPosTan(measure.length, end, null)
            assertEquals(50f, start[0], 0f)
            assertEquals(50f, start[1], 0f)
            assertEquals(50f, end[1], 0f)
            assertTrue(end[0] < start[0])
            harness.complete(1)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(3, harness.sent.size)
            assertEquals(0f, PathMeasure(harness.sent[2].getStroke(0).path, false).length, 0f)
            harness.complete(2)
        }
        instrumentation.waitForIdleSync()
    }

    @Test
    fun controlExitDiscardsQueuedHorizontalSwipe() {
        val harness = Harness()
        instrumentation.runOnMainSync {
            harness.scroll(120)
            harness.horizontal(1)
            harness.reset()
            harness.complete(0)
        }
        instrumentation.waitForIdleSync()
        assertEquals(1, harness.sent.size)
    }

    @Test
    fun cancelledQueuedScrollDoesNotCrashOrLoseTheFollowingClick() {
        val harness = Harness()
        instrumentation.runOnMainSync {
            harness.scroll(120) // Hold the first swipe in flight.
            harness.scroll(120)
            harness.scroll(-120)
            harness.rightClick()
            assertEquals(1, harness.sent.size)
            harness.complete(0)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(2, harness.sent.size)
            assertEquals(0f, PathMeasure(harness.sent[1].getStroke(0).path, false).length, 0f)
            harness.complete(1)
        }
        instrumentation.waitForIdleSync()
        assertEquals(2, harness.sent.size)
    }

    @Test
    fun unusableScrollAreaDoesNotStrandTheFollowingClick() {
        val harness = Harness()
        instrumentation.runOnMainSync {
            harness.scroll(120)
            harness.scroll(120, ScrollSafeInsets(top = 100, bottom = 100))
            harness.rightClick()
            harness.complete(0)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(2, harness.sent.size)
            assertEquals(0f, PathMeasure(harness.sent[1].getStroke(0).path, false).length, 0f)
            harness.complete(1)
        }
        instrumentation.waitForIdleSync()
    }

    @Test
    fun partialReversalStillScrollsAndPreservesTheClickBarrier() {
        val harness = Harness()
        instrumentation.runOnMainSync {
            harness.scroll(120)
            harness.scroll(240)
            harness.scroll(-120)
            harness.rightClick()
            harness.scroll(-120)
            harness.complete(0)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(2, harness.sent.size)
            assertTrue(verticalDistance(harness.sent[1]) > 0)
            harness.complete(1)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(3, harness.sent.size)
            assertEquals(0f, PathMeasure(harness.sent[2].getStroke(0).path, false).length, 0f)
            harness.complete(2)
        }
        instrumentation.waitForIdleSync()
        instrumentation.runOnMainSync {
            assertEquals(4, harness.sent.size)
            assertTrue(verticalDistance(harness.sent[3]) < 0)
            harness.complete(3)
        }
        instrumentation.waitForIdleSync()
    }

    private fun verticalDistance(gesture: GestureDescription): Float {
        val measure = PathMeasure(gesture.getStroke(0).path, false)
        val start = FloatArray(2)
        val end = FloatArray(2)
        measure.getPosTan(0f, start, null)
        measure.getPosTan(measure.length, end, null)
        return end[1] - start[1]
    }

    private class Harness {
        val sent = mutableListOf<GestureDescription>()
        private val callbacks = mutableListOf<AccessibilityService.GestureResultCallback>()
        private val dispatcher = PointerGestureDispatcher(
            service = object : AccessibilityService() {
                override fun onAccessibilityEvent(event: AccessibilityEvent?) = Unit
                override fun onInterrupt() = Unit
            },
            mainHandler = Handler(Looper.getMainLooper()),
            density = 1f,
            dispatchGesture = { gesture, callback, _ ->
                // Exercise real Android gesture construction and completion without sending
                // gestures to whichever app happens to be open on the test device.
                sent.add(gesture)
                callbacks.add(callback)
                true
            },
        )

        fun scroll(delta: Int, insets: ScrollSafeInsets = ScrollSafeInsets()) =
            dispatcher.scrollBy(delta, PointerCoordinates(50, 50), 100, 100, insets)

        fun rightClick() {
            dispatcher.buttonDown(MouseButton.RIGHT, PointerCoordinates(50, 50))
            dispatcher.buttonUp(MouseButton.RIGHT, PointerCoordinates(50, 50), 100, 100, 0)
        }

        fun horizontal(direction: Int) = dispatcher.swipeHorizontally(direction, PointerCoordinates(50, 50), 100, 100, ScrollSafeInsets())
        fun reset() = dispatcher.reset()

        fun complete(index: Int) = callbacks[index].onCompleted(sent[index])
    }
}
