package com.rohitvarma.foldbridge.inputmethod

import com.rohitvarma.foldbridge.transport.ClipboardCopyResult
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardCopyRoutingTest {
    @Test
    fun keepsSuccessfulEditableCopyOnNormalImePath() {
        val imeResult = ClipboardCopyResult(
            "selected editor text",
            "source=ime;finish=action_accepted;resultLength=20",
        )

        assertFalse(
            ClipboardCopyRouting.shouldUseAccessibilityFallback(
                imeResult,
                accessibilityAttached = true,
            ),
        )
    }

    @Test
    fun usesAccessibilityOnlyWhenImeHasNoSelection() {
        val imeResult = ClipboardCopyResult(
            null,
            "source=ime;finish=no_selection;resultLength=0",
        )

        assertTrue(
            ClipboardCopyRouting.shouldUseAccessibilityFallback(
                imeResult,
                accessibilityAttached = true,
            ),
        )
        assertFalse(
            ClipboardCopyRouting.shouldUseAccessibilityFallback(
                imeResult,
                accessibilityAttached = false,
            ),
        )
    }
}
