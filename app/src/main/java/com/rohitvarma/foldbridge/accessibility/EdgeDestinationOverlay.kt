package com.rohitvarma.foldbridge.accessibility

import android.content.Context
import android.content.SharedPreferences
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.widget.TextView
import com.rohitvarma.foldbridge.transport.EdgeDestination
import com.rohitvarma.foldbridge.transport.PointerEdge
import kotlin.math.roundToInt

internal class EdgeDestinationOverlay(
    private val context: Context,
    private val windowManager: WindowManager,
) {
    private data class PointerSample(
        val coordinates: PointerCoordinates,
        val width: Int,
        val height: Int,
    )

    private data class Entry(
        val destination: EdgeDestination,
        val view: TextView,
        val layoutParams: WindowManager.LayoutParams,
        var attached: Boolean,
    )

    private val density = context.resources.displayMetrics.density
    private val activationDistance = (144f * density).roundToInt().coerceAtLeast(1)
    private val entries = linkedMapOf<PointerEdge, Entry>()
    private val mainHandler = Handler(Looper.getMainLooper())
    private val preferences = EdgeDestinationBrightnessStore.preferences(context)
    private var brightnessPercent = EdgeDestinationBrightnessStore.read(context)
    private var lastPointerSample: PointerSample? = null
    private val preferenceListener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key != EdgeDestinationBrightnessStore.KEY_PHONE_LABEL_BRIGHTNESS_PERCENT) {
            return@OnSharedPreferenceChangeListener
        }
        mainHandler.post {
            brightnessPercent = EdgeDestinationBrightnessStore.read(context)
            applyBrightness()
        }
    }

    init {
        preferences.registerOnSharedPreferenceChangeListener(preferenceListener)
    }

    fun show(
        destinations: List<EdgeDestination>,
        coordinates: PointerCoordinates,
        width: Int,
        height: Int,
    ): Boolean {
        hide()
        brightnessPercent = EdgeDestinationBrightnessStore.read(context)
        destinations.distinctBy(EdgeDestination::edge).forEach { destination ->
            val view = createLabel(destination)
            val params = createLayoutParams(destination.edge)
            val attached = runCatching { windowManager.addView(view, params) }
                .onFailure {
                    Log.e(LOG_TAG, "Could not show ${destination.edge.wireName} destination", it)
                }
                .isSuccess
            entries[destination.edge] = Entry(destination, view, params, attached)
        }
        updatePointer(coordinates, width, height)
        return entries.values.all(Entry::attached)
    }

    fun updatePointer(coordinates: PointerCoordinates, width: Int, height: Int) {
        lastPointerSample = PointerSample(coordinates, width, height)
        applyBrightness()
    }

    private fun applyBrightness() {
        val sample = lastPointerSample
        entries.values.forEach { entry ->
            val proximity = if (sample == null) {
                0f
            } else {
                EdgeDestinationPolicy.proximity(
                    edge = entry.destination.edge,
                    pointerX = sample.coordinates.x,
                    pointerY = sample.coordinates.y,
                    width = sample.width,
                    height = sample.height,
                    threshold = activationDistance,
                )
            }
            entry.view.alpha = EdgeDestinationPolicy.alpha(brightnessPercent, proximity)
        }
    }

    fun reassert(): Boolean {
        if (entries.isEmpty()) return true
        entries.values.forEach { entry ->
            if (!entry.attached) return@forEach
            val removed = runCatching { windowManager.removeViewImmediate(entry.view) }
                .onFailure { Log.w(LOG_TAG, "Could not detach destination label", it) }
                .isSuccess
            if (removed) entry.attached = false
        }
        entries.values.forEach { entry ->
            if (entry.attached) return@forEach
            entry.attached = runCatching {
                windowManager.addView(entry.view, entry.layoutParams)
            }.onFailure { Log.e(LOG_TAG, "Could not restore destination label", it) }
                .isSuccess
        }
        return entries.values.all(Entry::attached)
    }

    fun hide() {
        entries.values.forEach { entry ->
            entry.view.animate().cancel()
            if (entry.attached) {
                runCatching { windowManager.removeViewImmediate(entry.view) }
                    .onFailure { Log.w(LOG_TAG, "Could not remove destination label", it) }
            }
        }
        entries.clear()
        lastPointerSample = null
    }

    fun close() {
        hide()
        mainHandler.removeCallbacksAndMessages(null)
        preferences.unregisterOnSharedPreferenceChangeListener(preferenceListener)
    }

    private fun createLabel(destination: EdgeDestination): TextView = TextView(context).apply {
        text = EdgeDestinationPolicy.label(destination)
        setTextColor(Color.rgb(241, 245, 249))
        textSize = 11.5f
        typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
        letterSpacing = 0.025f
        includeFontPadding = false
        gravity = Gravity.CENTER
        importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        setPadding(dp(12), dp(8), dp(12), dp(8))
        alpha = EdgeDestinationPolicy.alpha(brightnessPercent, 0f)
        elevation = 7f * density
        background = GradientDrawable().apply {
            shape = GradientDrawable.RECTANGLE
            cornerRadius = 18f * density
            setColor(Color.argb(210, 15, 23, 42))
            setStroke(dp(1), Color.argb(145, 96, 165, 250))
        }
    }

    private fun createLayoutParams(edge: PointerEdge) = WindowManager.LayoutParams(
        WindowManager.LayoutParams.WRAP_CONTENT,
        WindowManager.LayoutParams.WRAP_CONTENT,
        WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
        WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
            WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE or
            WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
            WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
        PixelFormat.TRANSLUCENT,
    ).apply {
        gravity = when (edge) {
            PointerEdge.LEFT -> Gravity.START or Gravity.CENTER_VERTICAL
            PointerEdge.RIGHT -> Gravity.END or Gravity.CENTER_VERTICAL
            PointerEdge.TOP -> Gravity.TOP or Gravity.CENTER_HORIZONTAL
            PointerEdge.BOTTOM -> Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL
        }
        x = if (edge == PointerEdge.LEFT || edge == PointerEdge.RIGHT) dp(10) else 0
        y = if (edge == PointerEdge.TOP) dp(52) else if (edge == PointerEdge.BOTTOM) dp(28) else 0
        title = "FoldBridge ${edge.wireName} destination"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
        } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
        }
    }

    private fun dp(value: Int): Int = (value * density).roundToInt().coerceAtLeast(1)

    private companion object {
        private const val LOG_TAG = "FoldBridge"
    }
}
