package com.rohitvarma.foldbridge.accessibility

import android.content.Context
import android.content.SharedPreferences

internal object EdgeDestinationBrightnessStore {
    const val KEY_PHONE_LABEL_BRIGHTNESS_PERCENT = "phone_label_brightness_percent"
    private const val PREFERENCES_NAME = "edge_destination_settings"

    fun read(context: Context): Int = EdgeDestinationPolicy.normalizeBrightnessPercent(
        preferences(context).getInt(
            KEY_PHONE_LABEL_BRIGHTNESS_PERCENT,
            EdgeDestinationPolicy.DEFAULT_BRIGHTNESS_PERCENT,
        ),
    )

    fun write(context: Context, brightnessPercent: Int) {
        preferences(context)
            .edit()
            .putInt(
                KEY_PHONE_LABEL_BRIGHTNESS_PERCENT,
                EdgeDestinationPolicy.normalizeBrightnessPercent(brightnessPercent),
            )
            .apply()
    }

    fun preferences(context: Context): SharedPreferences =
        context.getSharedPreferences(PREFERENCES_NAME, Context.MODE_PRIVATE)
}
