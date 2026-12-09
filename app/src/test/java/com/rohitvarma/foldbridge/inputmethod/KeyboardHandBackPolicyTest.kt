package com.rohitvarma.foldbridge.inputmethod

import com.rohitvarma.foldbridge.inputmethod.KeyboardHandBackPolicy.EnabledKeyboard
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class KeyboardHandBackPolicyTest {
    private val own = "com.rohitvarma.foldbridge.control/com.rohitvarma.foldbridge.inputmethod.FoldBridgeInputMethodService"
    private val gboard = "com.google.android.inputmethod.latin/com.android.inputmethod.latin.LatinIME"
    private val voice = "com.google.android.tts/.VoiceInputMethodService"
    private val enabled = listOf(
        EnabledKeyboard(voice, auxiliary = true),
        EnabledKeyboard(own, auxiliary = true),
        EnabledKeyboard(gboard, auxiliary = false),
    )

    @After
    fun endSession() = KeyboardInputRouter.onSessionEnded()

    @Test
    fun handsBackWhenSelectedWithNoDesktopInControl() {
        // A stray tap on the keyboard switcher selects it with nothing connected.
        assertTrue(KeyboardHandBackPolicy.shouldHandBack(selected = true, controlActive = false))
        assertFalse(KeyboardHandBackPolicy.shouldHandBack(selected = true, controlActive = true))
        assertFalse(KeyboardHandBackPolicy.shouldHandBack(selected = false, controlActive = false))
    }

    @Test
    fun returnsToTheRememberedKeyboardWhileItIsStillEnabled() {
        assertEquals(gboard, KeyboardHandBackPolicy.fallbackTarget(gboard, enabled, own))
        assertEquals(voice, KeyboardHandBackPolicy.fallbackTarget(voice, enabled, own))
    }

    @Test
    fun fallsBackToAKeyboardThatShowsKeys() {
        assertEquals(gboard, KeyboardHandBackPolicy.fallbackTarget(null, enabled, own))
        assertEquals(gboard, KeyboardHandBackPolicy.fallbackTarget("com.removed/.Ime", enabled, own))
        // Never itself, even if that is what was remembered.
        assertEquals(gboard, KeyboardHandBackPolicy.fallbackTarget(own, enabled, own))
        assertNull(
            KeyboardHandBackPolicy.fallbackTarget(null, listOf(EnabledKeyboard(own, true)), own),
        )
    }

    @Test
    fun remembersOnlyRealUserKeyboards() {
        assertTrue(KeyboardHandBackPolicy.isUserKeyboard(gboard, own))
        assertFalse(KeyboardHandBackPolicy.isUserKeyboard(own, own))
        assertFalse(KeyboardHandBackPolicy.isUserKeyboard(null, own))
        assertFalse(KeyboardHandBackPolicy.isUserKeyboard("", own))
        assertFalse(KeyboardHandBackPolicy.isUserKeyboard("null", own))
    }

    @Test
    fun routerTracksWhoOwnsControl() {
        assertFalse(KeyboardInputRouter.isControlActive)
        KeyboardInputRouter.onControlEntered()
        assertTrue(KeyboardInputRouter.isControlActive)
        // A quick out-and-back ends in control again.
        KeyboardInputRouter.onControlExited()
        KeyboardInputRouter.onControlEntered()
        assertTrue(KeyboardInputRouter.isControlActive)
        // A dropped connection never sends control_exit.
        KeyboardInputRouter.onSessionEnded()
        assertFalse(KeyboardInputRouter.isControlActive)
    }
}
