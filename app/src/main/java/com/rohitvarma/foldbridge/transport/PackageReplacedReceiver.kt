package com.rohitvarma.foldbridge.transport

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.util.Log

/**
 * Turns FoldBridge back on after an app update, but only if the user had left it on. An update
 * kills the process, and FoldBridge deliberately never restarts itself after a crash, so without
 * this every update needed a tap on the phone. Android allows a foreground service to start from
 * this broadcast.
 */
class PackageReplacedReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        if (!FoldBridgeService.isListenerLeftOn(context)) return
        runCatching { FoldBridgeService.start(context) }
            .onSuccess { Log.i(LOG_TAG, "Listener restored after an app update") }
            .onFailure { Log.w(LOG_TAG, "Could not restore the listener after an app update", it) }
    }

    private companion object {
        const val LOG_TAG = "FoldBridge"
    }
}
