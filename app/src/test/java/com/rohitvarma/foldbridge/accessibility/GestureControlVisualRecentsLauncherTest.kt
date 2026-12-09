package com.rohitvarma.foldbridge.accessibility

import android.app.Activity
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class GestureControlVisualRecentsLauncherTest {
    @Test
    fun onlyGestureControlAcceptanceSuppressesSystemRecentsFallback() {
        assertTrue(
            GestureControlVisualRecentsLauncher.visualRecentsAccepted(Activity.RESULT_OK),
        )
        assertFalse(
            GestureControlVisualRecentsLauncher.visualRecentsAccepted(Activity.RESULT_CANCELED),
        )
        assertFalse(GestureControlVisualRecentsLauncher.visualRecentsAccepted(42))
    }
}
