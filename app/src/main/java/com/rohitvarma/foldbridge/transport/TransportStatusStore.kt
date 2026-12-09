package com.rohitvarma.foldbridge.transport

import android.content.Context
import android.content.Intent

object TransportStatusStore {
    const val ACTION_STATUS_CHANGED = "com.rohitvarma.foldbridge.TRANSPORT_STATUS_CHANGED"

    @Volatile
    var current: TransportSnapshot = TransportSnapshot(
        state = TransportState.STOPPED,
        detail = "Transport has not been started",
    )
        private set

    internal fun publish(context: Context, snapshot: TransportSnapshot) {
        current = snapshot
        context.sendBroadcast(
            Intent(ACTION_STATUS_CHANGED).apply {
                setPackage(context.packageName)
            },
        )
    }
}
