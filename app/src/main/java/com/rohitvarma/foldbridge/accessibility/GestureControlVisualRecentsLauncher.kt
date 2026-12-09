package com.rohitvarma.foldbridge.accessibility

import android.app.Activity
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Handler
import android.util.Log

/** Requests GestureControl's existing Visual Recents without duplicating its UI or Shiiki logic. */
internal class GestureControlVisualRecentsLauncher(
    private val context: Context,
    private val mainHandler: Handler,
) {
    fun show(onResult: (accepted: Boolean) -> Unit) {
        var completed = false
        fun complete(accepted: Boolean) {
            if (completed) return
            completed = true
            onResult(accepted)
        }

        val resultReceiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context?, intent: Intent?) {
                complete(visualRecentsAccepted(resultCode))
            }
        }
        val intent = Intent(ACTION_SHOW_VISUAL_RECENTS).setComponent(
            ComponentName(GESTURE_CONTROL_PACKAGE, GESTURE_CONTROL_RECEIVER),
        )
        runCatching {
            context.sendOrderedBroadcast(
                intent,
                null,
                resultReceiver,
                mainHandler,
                Activity.RESULT_CANCELED,
                null,
                null,
            )
        }.onFailure { error ->
            Log.i(LOG_TAG, "GestureControl Visual Recents unavailable; using system Recents", error)
            complete(false)
        }
    }

    companion object {
        private const val LOG_TAG = "FoldBridge"
        private const val ACTION_SHOW_VISUAL_RECENTS =
            "com.rohitvarma.gesturecontrol.action.SHOW_VISUAL_RECENTS"
        private const val GESTURE_CONTROL_PACKAGE = "com.rohitvarma.gesturecontrol"
        private const val GESTURE_CONTROL_RECEIVER =
            "com.rohitvarma.gesturecontrol.ExternalVisualRecentsReceiver"

        internal fun visualRecentsAccepted(resultCode: Int): Boolean =
            resultCode == Activity.RESULT_OK
    }
}
