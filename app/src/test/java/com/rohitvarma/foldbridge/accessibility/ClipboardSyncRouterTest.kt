package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.ClipboardSyncInput
import com.rohitvarma.foldbridge.transport.ClipboardSyncResult
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardSyncRouterTest {
    private val attachedInputs = mutableListOf<FakeClipboardSyncInput>()

    @After
    fun cleanUpRouter() {
        ClipboardSyncRouter.stopControlSession()
        attachedInputs.forEach(ClipboardSyncRouter::detach)
    }

    @Test
    fun reArmsReplacementAccessibilityServiceDuringActiveControlSession() {
        val original = attachFake()
        ClipboardSyncRouter.startControlSession()

        original.stopControlSession()
        ClipboardSyncRouter.detach(original)
        val replacement = attachFake()

        assertEquals(1, original.startCount)
        assertEquals(1, replacement.startCount)
        assertTrue(ClipboardSyncRouter.poll(0).active)
    }

    @Test
    fun doesNotArmReplacementAfterControlSessionEnded() {
        val original = attachFake()
        ClipboardSyncRouter.startControlSession()
        ClipboardSyncRouter.stopControlSession()

        ClipboardSyncRouter.detach(original)
        val replacement = attachFake()

        assertEquals(0, replacement.startCount)
        assertEquals(1, replacement.stopCount)
        assertFalse(ClipboardSyncRouter.poll(0).active)
    }

    @Test
    fun staleDetachCannotRemoveReplacementService() {
        val original = attachFake()
        ClipboardSyncRouter.startControlSession()
        val replacement = attachFake()

        ClipboardSyncRouter.detach(original)

        assertTrue(ClipboardSyncRouter.poll(0).active)
        assertEquals(1, replacement.startCount)
    }

    private fun attachFake() = FakeClipboardSyncInput().also {
        attachedInputs += it
        ClipboardSyncRouter.attach(it)
    }

    private class FakeClipboardSyncInput : ClipboardSyncInput {
        var active = false
        var startCount = 0
        var stopCount = 0

        override fun startControlSession() {
            active = true
            startCount++
        }

        override fun poll(afterSequence: Long) = ClipboardSyncResult(
            active = active,
            sequence = 0,
            text = null,
            diagnostic = "source=test;finish=${if (active) "active" else "inactive"};resultLength=0",
        )

        override fun stopControlSession() {
            active = false
            stopCount++
        }
    }
}
