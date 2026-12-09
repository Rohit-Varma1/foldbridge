package com.rohitvarma.foldbridge.accessibility

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AccessibilityEnterRouterTest {
    @Test
    fun delegatesOnlyToTheCurrentlyAttachedService() {
        val first = AccessibilityEnterInput { true }
        val second = AccessibilityEnterInput { false }

        try {
            AccessibilityEnterRouter.attach(first)
            assertTrue(AccessibilityEnterRouter.performImeEnter())

            AccessibilityEnterRouter.attach(second)
            AccessibilityEnterRouter.detach(first)
            assertFalse(AccessibilityEnterRouter.performImeEnter())

            AccessibilityEnterRouter.detach(second)
            assertFalse(AccessibilityEnterRouter.performImeEnter())
        } finally {
            AccessibilityEnterRouter.detach(first)
            AccessibilityEnterRouter.detach(second)
        }
    }
}
