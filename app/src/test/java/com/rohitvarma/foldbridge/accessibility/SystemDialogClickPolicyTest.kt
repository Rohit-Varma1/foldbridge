package com.rohitvarma.foldbridge.accessibility

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SystemDialogClickPolicyTest {
    @Test
    fun recognizesInstallerPermissionAndSystemSurfaces() {
        assertTrue(shouldPreferSystemNodeClick(isSystemWindow = true, "com.example.app"))
        assertTrue(shouldPreferSystemNodeClick(false, "android"))
        assertTrue(shouldPreferSystemNodeClick(false, "com.google.android.packageinstaller"))
        assertTrue(shouldPreferSystemNodeClick(false, "com.samsung.android.permissioncontroller"))
        assertTrue(shouldPreferSystemNodeClick(false, "com.android.systemui"))
    }

    @Test
    fun leavesOrdinaryApplicationsOnTheExistingGesturePath() {
        assertFalse(shouldPreferSystemNodeClick(false, "com.openai.chatgpt"))
        assertFalse(shouldPreferSystemNodeClick(false, "com.android.settings"))
        assertFalse(shouldPreferSystemNodeClick(false, null))
    }

    @Test
    fun prefersTheDeepestThenSmallestClickableTarget() {
        val outer = SystemClickTargetRank(depth = 2, area = 40_000)
        val inner = SystemClickTargetRank(depth = 3, area = 60_000)
        val smallerInner = SystemClickTargetRank(depth = 3, area = 8_000)

        assertTrue(inner.isPreferredOver(outer))
        assertTrue(smallerInner.isPreferredOver(inner))
        assertFalse(outer.isPreferredOver(smallerInner))
    }
}
