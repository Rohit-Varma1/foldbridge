package com.rohitvarma.foldbridge.transport

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.content.res.Configuration
import android.os.Build
import android.os.IBinder
import android.util.Log
import com.rohitvarma.foldbridge.MainActivity
import com.rohitvarma.foldbridge.R
import com.rohitvarma.foldbridge.accessibility.PointerInputRouter
import com.rohitvarma.foldbridge.inputmethod.KeyboardInputRouter
import com.rohitvarma.foldbridge.inputmethod.UserKeyboardMemory
import com.rohitvarma.foldbridge.accessibility.AndroidActionRouter
import com.rohitvarma.foldbridge.accessibility.ClipboardSyncRouter

class FoldBridgeService : Service(), TransportObserver {
    private lateinit var transportServer: TransportServer

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
        startInForeground(TransportStatusStore.current)
        transportServer = TransportServer(
            port = TransportServer.DEFAULT_PORT,
            displayGeometry = {
                resources.displayMetrics.let { DisplayGeometry(it.widthPixels, it.heightPixels) }
            },
            observer = this,
            pointerInput = PointerInputRouter,
            keyboardInput = object : KeyboardInput by KeyboardInputRouter {
                override fun onControlEntered() {
                    // The desktop switches keyboards right after this; note the user's first.
                    UserKeyboardMemory.remember(this@FoldBridgeService)
                    KeyboardInputRouter.onControlEntered()
                }
            },
            clipboardSyncInput = ClipboardSyncRouter,
            androidActionInput = AndroidActionRouter,
            diagnostics = { Log.i(LOG_TAG, it) },
        )
        UserKeyboardMemory.remember(this)
        Log.i(LOG_TAG, "Service created")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            Log.i(LOG_TAG, "Stop requested")
            setListenerLeftOn(this, false)
            stopSelf()
        } else {
            if (intent?.getStringExtra(EXTRA_SOURCE) == SOURCE_DESKTOP) {
                // The desktop turned FoldBridge on over ADB: treat it like a tap on Turn on, so
                // it shows as on and comes back after an app update.
                Log.i(LOG_TAG, "Start requested by the desktop over ADB")
                setListenerLeftOn(this, true)
            }
            transportServer.start()
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        transportServer.stop()
        stopForeground(STOP_FOREGROUND_REMOVE)
        Log.i(LOG_TAG, "Service destroyed")
        super.onDestroy()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        // Rotation, fold or unfold: keep the desktop's model of the phone edges current.
        if (::transportServer.isInitialized) transportServer.onDisplayChanged()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onSnapshot(snapshot: TransportSnapshot) {
        TransportStatusStore.publish(this, snapshot)
        Log.i(LOG_TAG, "${snapshot.state}: ${snapshot.detail}")
        notificationManager.notify(NOTIFICATION_ID, buildNotification(snapshot))
    }

    private fun startInForeground(snapshot: TransportSnapshot) {
        val notification = buildNotification(snapshot)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(
                NOTIFICATION_ID,
                notification,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE,
            )
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    @Suppress("DEPRECATION")
    private fun buildNotification(snapshot: TransportSnapshot): Notification {
        val openApp = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val stopService = PendingIntent.getService(
            this,
            1,
            Intent(this, FoldBridgeService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

        val builder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            Notification.Builder(this, NOTIFICATION_CHANNEL_ID)
        } else {
            Notification.Builder(this)
        }

        return builder
            .setSmallIcon(R.drawable.foldbridge_icon_monochrome)
            .setContentTitle(getString(R.string.transport_notification_title))
            .setContentText("${snapshot.state}: ${snapshot.detail}")
            .setContentIntent(openApp)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setCategory(Notification.CATEGORY_SERVICE)
            .addAction(
                Notification.Action.Builder(
                    null,
                    getString(R.string.transport_notification_stop),
                    stopService,
                ).build(),
            )
            .build()
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return

        notificationManager.createNotificationChannel(
            NotificationChannel(
                NOTIFICATION_CHANNEL_ID,
                getString(R.string.transport_channel_name),
                NotificationManager.IMPORTANCE_LOW,
            ).apply {
                description = "Shows when FoldBridge is accepting input over USB"
                setShowBadge(false)
            },
        )
    }

    private val notificationManager: NotificationManager
        get() = getSystemService(NotificationManager::class.java)

    companion object {
        private const val LOG_TAG = "FoldBridge"
        private const val NOTIFICATION_CHANNEL_ID = "foldbridge_transport"
        private const val NOTIFICATION_ID = 19_772
        private const val ACTION_START = "com.rohitvarma.foldbridge.action.START"
        private const val EXTRA_SOURCE = "source"
        private const val SOURCE_DESKTOP = "desktop"
        private const val ACTION_STOP = "com.rohitvarma.foldbridge.action.STOP"

        fun start(context: Context) {
            setListenerLeftOn(context, true)
            val intent = Intent(context, FoldBridgeService::class.java).setAction(ACTION_START)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                context.startForegroundService(intent)
            } else {
                context.startService(intent)
            }
        }

        fun stop(context: Context) {
            setListenerLeftOn(context, false)
            context.stopService(Intent(context, FoldBridgeService::class.java))
        }

        /**
         * True when the user turned FoldBridge on and has not turned it off since. A crash or an
         * app update ends the process without changing it; only a deliberate Stop clears it.
         */
        internal fun isListenerLeftOn(context: Context): Boolean =
            preferences(context).getBoolean(KEY_LISTENER_LEFT_ON, false)

        private fun setListenerLeftOn(context: Context, leftOn: Boolean) {
            preferences(context).edit().putBoolean(KEY_LISTENER_LEFT_ON, leftOn).apply()
        }

        private fun preferences(context: Context) =
            context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE)

        private const val PREFERENCES = "foldbridge_transport"
        private const val KEY_LISTENER_LEFT_ON = "listener_left_on"
    }
}
