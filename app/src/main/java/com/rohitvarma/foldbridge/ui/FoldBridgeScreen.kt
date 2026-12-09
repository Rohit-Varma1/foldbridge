package com.rohitvarma.foldbridge.ui

import android.provider.Settings
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.rohitvarma.foldbridge.accessibility.EdgeDestinationPolicy
import com.rohitvarma.foldbridge.transport.TransportServer
import com.rohitvarma.foldbridge.transport.TransportSnapshot
import com.rohitvarma.foldbridge.transport.TransportState
import com.rohitvarma.foldbridge.ui.theme.FoldBridgeTheme
import com.rohitvarma.foldbridge.ui.theme.FoldColors
import kotlin.math.roundToInt

@Composable
fun FoldBridgeScreen(
    snapshot: TransportSnapshot,
    accessibilityEnabled: Boolean,
    keyboardEnabled: Boolean,
    keyboardSelected: Boolean,
    phoneLabelBrightnessPercent: Int,
    onPhoneLabelBrightnessChanged: (Int) -> Unit,
    onStart: () -> Unit,
    onStop: () -> Unit,
    onOpenAccessibilitySettings: () -> Unit,
    onOpenKeyboardSettings: () -> Unit,
    onShowKeyboardPicker: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val motion = rememberMotionEnabled()
    Box(
        modifier
            .fillMaxSize()
            .background(FoldColors.Background),
    ) {
        AmbientGlow(motion)
        Column(
            Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .verticalScroll(rememberScrollState())
                .navigationBarsPadding()
                .padding(horizontal = 20.dp, vertical = 16.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Column(Modifier.widthIn(max = 560.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                Header(snapshot.state, motion)
                ConnectionHero(snapshot, motion, onStart, onStop)
                SetupCard(
                    running = snapshot.state != TransportState.STOPPED && snapshot.state != TransportState.ERROR,
                    accessibilityEnabled = accessibilityEnabled,
                    keyboardEnabled = keyboardEnabled,
                    keyboardSelected = keyboardSelected,
                    onStart = onStart,
                    onOpenAccessibilitySettings = onOpenAccessibilitySettings,
                    onOpenKeyboardSettings = onOpenKeyboardSettings,
                    onShowKeyboardPicker = onShowKeyboardPicker,
                )
                EdgeLabelCard(phoneLabelBrightnessPercent, onPhoneLabelBrightnessChanged)
                GuideCard()
                Text(
                    "FoldBridge never records what you type or copy.",
                    style = TextStyles.caption,
                    color = FoldColors.Tertiary,
                    modifier = Modifier.fillMaxWidth().padding(top = 2.dp, bottom = 8.dp),
                )
            }
        }
    }
}

// MARK: Header

@Composable
private fun Header(state: TransportState, motion: Boolean) {
    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 8.dp)) {
        Column(Modifier.weight(1f)) {
            Text("FoldBridge", fontSize = 30.sp, fontWeight = FontWeight.Bold, color = FoldColors.Text)
            Text(
                "Control this phone from your Windows PC or Mac.",
                style = TextStyles.body,
                color = FoldColors.Secondary,
            )
        }
        StatusPill(state, motion)
    }
}

@Composable
private fun StatusPill(state: TransportState, motion: Boolean) {
    val (color, label) = when (state) {
        TransportState.CONNECTED -> FoldColors.Mint to "Connected"
        TransportState.LISTENING -> FoldColors.Accent to "Ready"
        TransportState.STARTING -> FoldColors.Amber to "Starting"
        TransportState.ERROR -> FoldColors.Rose to "Problem"
        TransportState.STOPPED -> Color.White.copy(alpha = 0.45f) to "Off"
    }
    val pulses = motion && state != TransportState.STOPPED && state != TransportState.ERROR
    val transition = rememberInfiniteTransition(label = "pulse")
    val pulse by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(1600, easing = LinearEasing)),
        label = "pulse",
    )
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier
            .clip(CircleShape)
            .background(color.copy(alpha = 0.12f))
            .border(1.dp, color.copy(alpha = 0.32f), CircleShape)
            .padding(horizontal = 12.dp, vertical = 7.dp)
            .semantics { contentDescription = "Status: $label" },
    ) {
        Canvas(Modifier.size(14.dp)) {
            if (pulses) {
                drawCircle(color.copy(alpha = 0.35f * (1f - pulse)), radius = size.minDimension / 2 * (0.4f + 0.6f * pulse))
            }
            drawCircle(color, radius = size.minDimension / 4.2f)
        }
        Spacer(Modifier.width(7.dp))
        Text(label, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = FoldColors.Text)
    }
}

// MARK: Connection hero

@Composable
private fun ConnectionHero(
    snapshot: TransportSnapshot,
    motion: Boolean,
    onStart: () -> Unit,
    onStop: () -> Unit,
) {
    val state = snapshot.state
    val running = state == TransportState.STARTING || state == TransportState.LISTENING || state == TransportState.CONNECTED
    var detailsOpen by rememberSaveable { mutableStateOf(false) }
    GlassCard {
        ConnectionIllustration(state, motion)
        Spacer(Modifier.height(14.dp))
        Text(
            when (state) {
                TransportState.CONNECTED -> "Connected to your computer"
                TransportState.LISTENING -> "Waiting for your computer"
                TransportState.STARTING -> "Starting FoldBridge…"
                TransportState.ERROR -> "FoldBridge hit a problem"
                TransportState.STOPPED -> "FoldBridge is off"
            },
            fontSize = 20.sp,
            fontWeight = FontWeight.Bold,
            color = FoldColors.Text,
        )
        Spacer(Modifier.height(4.dp))
        Text(
            when (state) {
                TransportState.CONNECTED -> "Move your mouse off the edge of your computer screen that shows the Phone hint."
                TransportState.LISTENING -> "Start FoldBridge on your Windows PC or Mac. It connects through USB or Wireless debugging."
                TransportState.STARTING -> "Opening a private connection on this phone."
                TransportState.ERROR -> snapshot.detail
                TransportState.STOPPED -> "Turn it on, then start FoldBridge on your computer."
            },
            style = TextStyles.body,
            color = FoldColors.Secondary,
        )
        Spacer(Modifier.height(16.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (running) {
                QuietButton("Turn off", onClick = onStop)
            } else {
                GradientButton("Turn on FoldBridge", onClick = onStart)
            }
            Spacer(Modifier.weight(1f))
            Text(
                if (detailsOpen) "Hide details" else "Details",
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium,
                color = FoldColors.Accent,
                modifier = Modifier
                    .clip(CircleShape)
                    .clickable { detailsOpen = !detailsOpen }
                    .padding(horizontal = 10.dp, vertical = 8.dp),
            )
        }
        AnimatedVisibility(
            visible = detailsOpen,
            enter = fadeIn() + expandVertically(),
            exit = fadeOut() + shrinkVertically(),
        ) {
            Column(
                Modifier
                    .padding(top = 12.dp)
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(Color.Black.copy(alpha = 0.25f))
                    .padding(14.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                DetailRow("State", state.name.lowercase().replaceFirstChar { it.uppercase() })
                DetailRow("Listener", "${TransportServer.LOOPBACK_ADDRESS}:${TransportServer.DEFAULT_PORT}")
                DetailRow("Detail", snapshot.detail)
                snapshot.clientAddress?.let { DetailRow("Client", it) }
                snapshot.sessionId?.let { DetailRow("Session", it) }
            }
        }
    }
}

/// A computer and this phone, joined by a link that flows while FoldBridge is connected.
@Composable
private fun ConnectionIllustration(state: TransportState, motion: Boolean) {
    val connected = state == TransportState.CONNECTED
    val waiting = state == TransportState.LISTENING || state == TransportState.STARTING
    val transition = rememberInfiniteTransition(label = "link")
    val flow by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(if (connected) 1300 else 2600, easing = LinearEasing)),
        label = "flow",
    )
    val glow by transition.animateFloat(
        initialValue = 0.55f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(2200), RepeatMode.Reverse),
        label = "glow",
    )
    val linkColor by animateColorAsState(
        when {
            connected -> FoldColors.Mint
            waiting -> FoldColors.Accent
            state == TransportState.ERROR -> FoldColors.Rose
            else -> Color.White.copy(alpha = 0.25f)
        },
        label = "linkColor",
    )
    Canvas(
        Modifier
            .fillMaxWidth()
            .height(118.dp)
            .semantics { contentDescription = if (connected) "Computer connected to this phone" else "Computer not connected" },
    ) {
        val unit = size.height / 118f
        val laptopW = 118f * unit
        val laptopH = 74f * unit
        val phoneW = 42f * unit
        val phoneH = 86f * unit
        val gap = size.width * 0.16f
        val total = laptopW + gap + phoneW + gap * 0.3f
        val left = (size.width - total) / 2
        val cy = size.height / 2
        val laptopTop = cy - laptopH / 2 - 6 * unit
        val phoneLeft = left + laptopW + gap
        val phoneTop = cy - phoneH / 2

        // Link between the two devices.
        val start = Offset(left + laptopW + 8 * unit, cy)
        val end = Offset(phoneLeft - 8 * unit, cy)
        drawLine(linkColor.copy(alpha = 0.25f), start, end, strokeWidth = 3 * unit, cap = StrokeCap.Round)
        if (connected || waiting) {
            val dots = if (connected) 4 else 2
            for (i in 0 until dots) {
                val t = ((if (motion) flow else 0.5f) + i.toFloat() / dots) % 1f
                val x = start.x + (end.x - start.x) * t
                val fade = if (connected) 1f else 0.6f
                drawCircle(linkColor.copy(alpha = fade * (1f - kotlin.math.abs(t - 0.5f))), radius = 3.2f * unit, center = Offset(x, cy))
            }
        }

        // Laptop.
        val screenBrush = Brush.linearGradient(
            listOf(FoldColors.Accent.copy(alpha = 0.55f), FoldColors.Violet.copy(alpha = 0.45f)),
            start = Offset(left, laptopTop),
            end = Offset(left + laptopW, laptopTop + laptopH),
        )
        drawRoundRect(Color(0xFF111827), Offset(left, laptopTop), Size(laptopW, laptopH), CornerRadius(9 * unit))
        drawRoundRect(screenBrush, Offset(left + 4 * unit, laptopTop + 4 * unit), Size(laptopW - 8 * unit, laptopH - 8 * unit), CornerRadius(6 * unit))
        drawRoundRect(Color.White.copy(alpha = 0.28f), Offset(left, laptopTop), Size(laptopW, laptopH), CornerRadius(9 * unit), style = Stroke(1.2f * unit))
        drawRoundRect(
            Color.White.copy(alpha = 0.30f),
            Offset(left - 8 * unit, laptopTop + laptopH + 3 * unit),
            Size(laptopW + 16 * unit, 5 * unit),
            CornerRadius(3 * unit),
        )
        // "Phone →" hint on the laptop's edge.
        drawRoundRect(
            FoldColors.Accent.copy(alpha = if (connected) glow else 0.35f),
            Offset(left + laptopW - 7 * unit, laptopTop + laptopH * 0.3f),
            Size(3 * unit, laptopH * 0.4f),
            CornerRadius(2 * unit),
        )

        // Phone.
        if (connected) {
            drawRoundRect(
                FoldColors.Accent.copy(alpha = 0.18f * glow),
                Offset(phoneLeft - 8 * unit, phoneTop - 8 * unit),
                Size(phoneW + 16 * unit, phoneH + 16 * unit),
                CornerRadius(18 * unit),
            )
        }
        drawRoundRect(Color(0xFF0B0F1A), Offset(phoneLeft, phoneTop), Size(phoneW, phoneH), CornerRadius(11 * unit))
        val phoneBrush = Brush.linearGradient(
            listOf(
                FoldColors.Accent.copy(alpha = if (connected) 0.95f else 0.5f),
                FoldColors.Violet.copy(alpha = if (connected) 0.9f else 0.4f),
            ),
            start = Offset(phoneLeft, phoneTop),
            end = Offset(phoneLeft + phoneW, phoneTop + phoneH),
        )
        drawRoundRect(phoneBrush, Offset(phoneLeft + 3 * unit, phoneTop + 3 * unit), Size(phoneW - 6 * unit, phoneH - 6 * unit), CornerRadius(8.5f * unit))
        drawRoundRect(Color.Black, Offset(phoneLeft + phoneW * 0.35f, phoneTop + 7 * unit), Size(phoneW * 0.3f, 3.5f * unit), CornerRadius(2 * unit))
        drawRoundRect(Color.White.copy(alpha = 0.32f), Offset(phoneLeft, phoneTop), Size(phoneW, phoneH), CornerRadius(11 * unit), style = Stroke(1.2f * unit))
        if (connected) drawCursor(Offset(phoneLeft + phoneW * 0.42f, phoneTop + phoneH * 0.42f), unit)
    }
}

private fun DrawScope.drawCursor(tip: Offset, unit: Float) {
    val path = androidx.compose.ui.graphics.Path().apply {
        moveTo(tip.x, tip.y)
        lineTo(tip.x, tip.y + 17 * unit)
        lineTo(tip.x + 4.5f * unit, tip.y + 13 * unit)
        lineTo(tip.x + 8 * unit, tip.y + 19.5f * unit)
        lineTo(tip.x + 10.5f * unit, tip.y + 18.3f * unit)
        lineTo(tip.x + 7.2f * unit, tip.y + 12 * unit)
        lineTo(tip.x + 12.5f * unit, tip.y + 12 * unit)
        close()
    }
    drawPath(path, Color.White)
    drawPath(path, Color.Black.copy(alpha = 0.55f), style = Stroke(1f * unit))
}

@Composable
private fun DetailRow(label: String, value: String) {
    Row {
        Text(label, style = TextStyles.caption, color = FoldColors.Tertiary, modifier = Modifier.width(72.dp))
        Text(
            value,
            fontSize = 12.5.sp,
            fontFamily = FontFamily.Monospace,
            color = FoldColors.Text,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

// MARK: Setup

@Composable
private fun SetupCard(
    running: Boolean,
    accessibilityEnabled: Boolean,
    keyboardEnabled: Boolean,
    keyboardSelected: Boolean,
    onStart: () -> Unit,
    onOpenAccessibilitySettings: () -> Unit,
    onOpenKeyboardSettings: () -> Unit,
    onShowKeyboardPicker: () -> Unit,
) {
    val done = listOf(accessibilityEnabled, keyboardEnabled, running).count { it }
    GlassCard {
        CardTitle("Setup", "$done of 3 ready")
        Spacer(Modifier.height(12.dp))
        SetupStep(
            number = 1,
            title = "Pointer control",
            detail = if (accessibilityEnabled) {
                "On. Shows the mouse pointer and performs taps, scrolling, and navigation."
            } else {
                "Open Accessibility, choose FoldBridge pointer control, and turn it on."
            },
            complete = accessibilityEnabled,
            action = if (accessibilityEnabled) null else "Open settings" to onOpenAccessibilitySettings,
        )
        StepDivider()
        SetupStep(
            number = 2,
            title = "Computer keyboard",
            detail = when {
                keyboardSelected -> "Active now. Typing on your computer goes to this phone."
                keyboardEnabled -> "Ready. FoldBridge switches to it while you control the phone and switches back when you leave."
                else -> "Enable the invisible FoldBridge keyboard once so you can type from your computer."
            },
            complete = keyboardEnabled,
            action = when {
                !keyboardEnabled -> "Enable" to onOpenKeyboardSettings
                !keyboardSelected -> "Switch now" to onShowKeyboardPicker
                else -> null
            },
            actionIsQuiet = keyboardEnabled,
        )
        StepDivider()
        SetupStep(
            number = 3,
            title = "FoldBridge running",
            detail = if (running) "Listening privately on this phone for your computer." else "Turn it on so your computer can connect.",
            complete = running,
            action = if (running) null else "Turn on" to onStart,
        )
    }
}

@Composable
private fun SetupStep(
    number: Int,
    title: String,
    detail: String,
    complete: Boolean,
    action: Pair<String, () -> Unit>?,
    actionIsQuiet: Boolean = false,
) {
    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(vertical = 4.dp)) {
        Box(
            contentAlignment = Alignment.Center,
            modifier = Modifier
                .size(30.dp)
                .clip(CircleShape)
                .background(if (complete) FoldColors.Mint.copy(alpha = 0.16f) else FoldColors.Amber.copy(alpha = 0.14f)),
        ) {
            if (complete) {
                Canvas(Modifier.size(13.dp)) {
                    val path = androidx.compose.ui.graphics.Path().apply {
                        moveTo(size.width * 0.1f, size.height * 0.55f)
                        lineTo(size.width * 0.4f, size.height * 0.82f)
                        lineTo(size.width * 0.92f, size.height * 0.2f)
                    }
                    drawPath(path, FoldColors.Mint, style = Stroke(2.2.dp.toPx(), cap = StrokeCap.Round))
                }
            } else {
                Text("$number", fontSize = 13.sp, fontWeight = FontWeight.Bold, color = FoldColors.Amber)
            }
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(title, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = FoldColors.Text)
            Text(detail, style = TextStyles.caption, color = FoldColors.Secondary)
        }
        if (action != null) {
            Spacer(Modifier.width(10.dp))
            if (actionIsQuiet) QuietButton(action.first, compact = true, onClick = action.second)
            else GradientButton(action.first, compact = true, onClick = action.second)
        }
    }
}

@Composable
private fun StepDivider() {
    Box(
        Modifier
            .padding(start = 42.dp, top = 6.dp, bottom = 6.dp)
            .fillMaxWidth()
            .height(1.dp)
            .background(FoldColors.CardStroke),
    )
}

// MARK: Edge labels

@Composable
private fun EdgeLabelCard(brightnessPercent: Int, onChange: (Int) -> Unit) {
    GlassCard {
        CardTitle("Edge labels", "$brightnessPercent%")
        Spacer(Modifier.height(4.dp))
        Text(
            "How bright the Laptop and Monitor hints are at this phone's edges while you control it. Your computer has its own setting.",
            style = TextStyles.caption,
            color = FoldColors.Secondary,
        )
        Spacer(Modifier.height(14.dp))
        Box(
            contentAlignment = Alignment.CenterStart,
            modifier = Modifier
                .fillMaxWidth()
                .height(64.dp)
                .clip(RoundedCornerShape(14.dp))
                .background(Brush.linearGradient(listOf(Color(0xFF1B2440), Color(0xFF2A1E44))))
                .border(1.dp, FoldColors.CardStroke, RoundedCornerShape(14.dp)),
        ) {
            // Live preview: the same pill the phone shows at its edge.
            EdgeLabelPreview("←  Laptop", Modifier.padding(start = 10.dp).alpha(brightnessPercent / 100f))
            Text(
                "Preview",
                style = TextStyles.caption,
                color = FoldColors.Tertiary,
                modifier = Modifier.align(Alignment.CenterEnd).padding(end = 14.dp),
            )
        }
        Slider(
            value = brightnessPercent.toFloat(),
            onValueChange = { onChange(it.roundToInt()) },
            valueRange = EdgeDestinationPolicy.MIN_BRIGHTNESS_PERCENT.toFloat()..EdgeDestinationPolicy.MAX_BRIGHTNESS_PERCENT.toFloat(),
            colors = SliderDefaults.colors(
                thumbColor = Color.White,
                activeTrackColor = FoldColors.Accent,
                inactiveTrackColor = Color.White.copy(alpha = 0.12f),
            ),
            modifier = Modifier.semantics { contentDescription = "Edge label brightness" },
        )
        Row {
            Text("Subtle", style = TextStyles.caption, color = FoldColors.Tertiary)
            Spacer(Modifier.weight(1f))
            Text("Fully visible", style = TextStyles.caption, color = FoldColors.Tertiary)
        }
    }
}

@Composable
private fun EdgeLabelPreview(text: String, modifier: Modifier = Modifier) {
    Text(
        text,
        fontSize = 11.5.sp,
        fontWeight = FontWeight.SemiBold,
        color = FoldColors.Text,
        modifier = modifier
            .clip(RoundedCornerShape(18.dp))
            .background(FoldColors.LabelFill)
            .border(1.dp, FoldColors.Accent.copy(alpha = 0.57f), RoundedCornerShape(18.dp))
            .padding(horizontal = 12.dp, vertical = 7.dp),
    )
}

// MARK: Guide

@Composable
private fun GuideCard() {
    GlassCard {
        CardTitle("While you control the phone", null)
        Spacer(Modifier.height(12.dp))
        GuideRow(listOf("Click"), "Tap · hold to long-press · drag to select")
        GuideRow(listOf("Scroll"), "Scroll · two-finger sideways swipe dismisses")
        GuideRow(listOf("Esc"), "Back · middle-click Home")
        GuideRow(listOf("Ctrl", "Alt", "H"), "Home · Ctrl Alt R for Recents")
        GuideRow(listOf("Cmd/Ctrl", "V"), "Paste computer text here")
        GuideRow(listOf("Cmd/Ctrl", "C"), "Copy phone text to the computer")
        GuideRow(listOf("Ctrl", "Alt", "Q"), "Emergency stop on the computer")
        Spacer(Modifier.height(6.dp))
        Text(
            "On a Mac, Alt is the Option key; paste and copy use Command.",
            style = TextStyles.caption,
            color = FoldColors.Tertiary,
        )
    }
}

@Composable
private fun GuideRow(keys: List<String>, text: String) {
    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(vertical = 4.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(4.dp), modifier = Modifier.width(122.dp)) {
            keys.forEach { KeyCap(it) }
        }
        Text(text, style = TextStyles.caption, color = FoldColors.Secondary)
    }
}

@Composable
private fun KeyCap(text: String) {
    Text(
        text,
        fontSize = 11.sp,
        fontWeight = FontWeight.SemiBold,
        color = FoldColors.Text,
        modifier = Modifier
            .clip(RoundedCornerShape(6.dp))
            .background(Brush.verticalGradient(listOf(Color.White.copy(alpha = 0.14f), Color.White.copy(alpha = 0.06f))))
            .border(1.dp, Color.White.copy(alpha = 0.14f), RoundedCornerShape(6.dp))
            .padding(horizontal = 7.dp, vertical = 3.dp),
    )
}

// MARK: Building blocks

@Composable
private fun GlassCard(content: @Composable ColumnScope.() -> Unit) {
    Column(
        Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(24.dp))
            .background(FoldColors.Card)
            .border(1.dp, FoldColors.CardStroke, RoundedCornerShape(24.dp))
            .padding(20.dp),
        content = content,
    )
}

@Composable
private fun CardTitle(title: String, trailing: String?) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(
            Modifier
                .size(width = 4.dp, height = 18.dp)
                .clip(CircleShape)
                .background(FoldColors.Gradient),
        )
        Spacer(Modifier.width(10.dp))
        Text(title, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, color = FoldColors.Text, modifier = Modifier.weight(1f))
        if (trailing != null) {
            Text(trailing, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = FoldColors.Accent)
        }
    }
}

@Composable
private fun GradientButton(text: String, compact: Boolean = false, onClick: () -> Unit) {
    Box(
        contentAlignment = Alignment.Center,
        modifier = Modifier
            .clip(CircleShape)
            .background(FoldColors.Gradient)
            .border(1.dp, Color.White.copy(alpha = 0.18f), CircleShape)
            .clickable(onClick = onClick)
            .padding(horizontal = if (compact) 14.dp else 22.dp, vertical = if (compact) 8.dp else 12.dp),
    ) {
        Text(text, fontSize = if (compact) 13.sp else 15.sp, fontWeight = FontWeight.SemiBold, color = Color.White)
    }
}

@Composable
private fun QuietButton(text: String, compact: Boolean = false, onClick: () -> Unit) {
    Box(
        contentAlignment = Alignment.Center,
        modifier = Modifier
            .clip(CircleShape)
            .background(Color.White.copy(alpha = 0.08f))
            .border(BorderStroke(1.dp, FoldColors.CardStroke), CircleShape)
            .clickable(onClick = onClick)
            .padding(horizontal = if (compact) 14.dp else 22.dp, vertical = if (compact) 8.dp else 12.dp),
    ) {
        Text(text, fontSize = if (compact) 13.sp else 15.sp, fontWeight = FontWeight.SemiBold, color = FoldColors.Text)
    }
}

/// Two slow color fields behind the content, like the Mac app and the downloads site.
@Composable
private fun BoxScope.AmbientGlow(motion: Boolean) {
    val transition = rememberInfiniteTransition(label = "ambient")
    val drift by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(14_000), RepeatMode.Reverse),
        label = "drift",
    )
    val t = if (motion) drift else 0.5f
    Box(
        Modifier
            .matchParentSize()
            .drawBehind {
                val w = size.width
                val h = size.height
                drawCircle(
                    Brush.radialGradient(
                        listOf(FoldColors.Accent.copy(alpha = 0.26f), Color.Transparent),
                        center = Offset(w * (0.05f + 0.15f * t), h * (0.04f + 0.06f * t)),
                        radius = w * 0.9f,
                    ),
                    radius = w * 0.9f,
                    center = Offset(w * (0.05f + 0.15f * t), h * (0.04f + 0.06f * t)),
                )
                drawCircle(
                    Brush.radialGradient(
                        listOf(FoldColors.Violet.copy(alpha = 0.20f), Color.Transparent),
                        center = Offset(w * (0.95f - 0.12f * t), h * (0.30f + 0.08f * t)),
                        radius = w * 0.85f,
                    ),
                    radius = w * 0.85f,
                    center = Offset(w * (0.95f - 0.12f * t), h * (0.30f + 0.08f * t)),
                )
            },
    )
}

/// Honors the system "Remove animations" setting.
@Composable
private fun rememberMotionEnabled(): Boolean {
    val context = LocalContext.current
    return remember {
        Settings.Global.getFloat(context.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) != 0f
    }
}

private object TextStyles {
    val body = androidx.compose.ui.text.TextStyle(fontSize = 14.sp, lineHeight = 20.sp)
    val caption = androidx.compose.ui.text.TextStyle(fontSize = 12.5.sp, lineHeight = 17.sp)
}

@Preview(showBackground = true, backgroundColor = 0xFF0A0E19, heightDp = 1400)
@Composable
private fun FoldBridgeScreenPreview() {
    FoldBridgeTheme {
        FoldBridgeScreen(
            snapshot = TransportSnapshot(TransportState.CONNECTED, "Handshake OK (protocol v2)", "/127.0.0.1:35757", "9dee8f1c"),
            accessibilityEnabled = true,
            keyboardEnabled = true,
            keyboardSelected = false,
            phoneLabelBrightnessPercent = 84,
            onPhoneLabelBrightnessChanged = {},
            onStart = {},
            onStop = {},
            onOpenAccessibilitySettings = {},
            onOpenKeyboardSettings = {},
            onShowKeyboardPicker = {},
        )
    }
}
