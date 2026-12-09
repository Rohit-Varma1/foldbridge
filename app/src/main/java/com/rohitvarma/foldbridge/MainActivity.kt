package com.rohitvarma.foldbridge

import android.Manifest
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.inputmethod.InputMethodManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import com.rohitvarma.foldbridge.accessibility.EdgeDestinationBrightnessStore
import com.rohitvarma.foldbridge.accessibility.EdgeDestinationPolicy
import com.rohitvarma.foldbridge.accessibility.FoldBridgeAccessibilityService
import com.rohitvarma.foldbridge.inputmethod.FoldBridgeInputMethodService
import com.rohitvarma.foldbridge.transport.FoldBridgeService
import com.rohitvarma.foldbridge.transport.TransportStatusStore
import com.rohitvarma.foldbridge.ui.FoldBridgeScreen
import com.rohitvarma.foldbridge.ui.theme.FoldBridgeTheme

class MainActivity : ComponentActivity() {
    private var transportSnapshot by mutableStateOf(TransportStatusStore.current)
    private var accessibilityEnabled by mutableStateOf(false)
    private var keyboardEnabled by mutableStateOf(false)
    private var keyboardSelected by mutableStateOf(false)
    private var phoneLabelBrightnessPercent by mutableIntStateOf(
        EdgeDestinationPolicy.DEFAULT_BRIGHTNESS_PERCENT,
    )
    private var receiverRegistered = false

    private val notificationPermission = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { /* The foreground service can run even when notification permission is denied. */ }

    private val statusReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            refreshStatus()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        phoneLabelBrightnessPercent = EdgeDestinationBrightnessStore.read(this)
        enableEdgeToEdge()
        setContent {
            FoldBridgeTheme {
                FoldBridgeScreen(
                    snapshot = transportSnapshot,
                    accessibilityEnabled = accessibilityEnabled,
                    keyboardEnabled = keyboardEnabled,
                    keyboardSelected = keyboardSelected,
                    phoneLabelBrightnessPercent = phoneLabelBrightnessPercent,
                    onPhoneLabelBrightnessChanged = ::setPhoneLabelBrightness,
                    onStart = ::startTransport,
                    onStop = { FoldBridgeService.stop(this) },
                    onOpenAccessibilitySettings = ::openAccessibilitySettings,
                    onOpenKeyboardSettings = ::openKeyboardSettings,
                    onShowKeyboardPicker = ::showKeyboardPicker,
                )
            }
        }
    }

    override fun onStart() {
        super.onStart()
        refreshStatus()
        ContextCompat.registerReceiver(
            this,
            statusReceiver,
            IntentFilter().apply {
                addAction(TransportStatusStore.ACTION_STATUS_CHANGED)
                addAction(FoldBridgeAccessibilityService.ACTION_ACCESSIBILITY_STATUS_CHANGED)
            },
            ContextCompat.RECEIVER_NOT_EXPORTED,
        )
        receiverRegistered = true
    }

    override fun onResume() {
        super.onResume()
        refreshStatus()
    }

    override fun onStop() {
        if (receiverRegistered) {
            unregisterReceiver(statusReceiver)
            receiverRegistered = false
        }
        super.onStop()
    }

    private fun startTransport() {
        if (
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
        FoldBridgeService.start(this)
    }

    private fun openAccessibilitySettings() {
        startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
    }

    private fun openKeyboardSettings() {
        startActivity(Intent(Settings.ACTION_INPUT_METHOD_SETTINGS))
    }

    private fun showKeyboardPicker() {
        getSystemService(InputMethodManager::class.java).showInputMethodPicker()
    }

    private fun setPhoneLabelBrightness(brightnessPercent: Int) {
        phoneLabelBrightnessPercent = EdgeDestinationPolicy.normalizeBrightnessPercent(
            brightnessPercent,
        )
        EdgeDestinationBrightnessStore.write(this, phoneLabelBrightnessPercent)
    }

    private fun refreshStatus() {
        transportSnapshot = TransportStatusStore.current
        accessibilityEnabled = FoldBridgeAccessibilityService.isEnabled(this)
        keyboardEnabled = FoldBridgeInputMethodService.isEnabled(this)
        keyboardSelected = FoldBridgeInputMethodService.isSelected(this)
        phoneLabelBrightnessPercent = EdgeDestinationBrightnessStore.read(this)
    }
}
