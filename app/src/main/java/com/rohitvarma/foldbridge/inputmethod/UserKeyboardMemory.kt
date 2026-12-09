package com.rohitvarma.foldbridge.inputmethod

import android.content.Context
import android.provider.Settings

/**
 * Remembers the keyboard the user actually types with, so the FoldBridge keyboard can return to
 * it even when Android has no "previous keyboard" to offer.
 */
internal object UserKeyboardMemory {
    private const val PREFERENCES = "foldbridge_keyboard"
    private const val KEY_USER_KEYBOARD = "user_keyboard"

    /** Call while the user's own keyboard may still be selected, before a desktop switches it. */
    fun remember(context: Context) {
        val current = Settings.Secure.getString(
            context.contentResolver,
            Settings.Secure.DEFAULT_INPUT_METHOD,
        )
        val ownId = FoldBridgeInputMethodService.ownId(context)
        if (!KeyboardHandBackPolicy.isUserKeyboard(current, ownId) || current == saved(context)) return
        preferences(context).edit().putString(KEY_USER_KEYBOARD, current).apply()
    }

    fun saved(context: Context): String? = preferences(context).getString(KEY_USER_KEYBOARD, null)

    private fun preferences(context: Context) =
        context.applicationContext.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE)
}
