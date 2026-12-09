package com.rohitvarma.foldbridge.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable

// A fixed dark scheme: wallpaper-derived dynamic colors produced light containers under
// light-on-dark text, so FoldBridge always uses its own palette.
private val FoldBridgeColorScheme = darkColorScheme(
    primary = FoldColors.Accent,
    onPrimary = FoldColors.Background,
    primaryContainer = FoldColors.Accent.copy(alpha = 0.18f),
    onPrimaryContainer = FoldColors.Text,
    secondary = FoldColors.Violet,
    onSecondary = FoldColors.Background,
    tertiary = FoldColors.Mint,
    background = FoldColors.Background,
    onBackground = FoldColors.Text,
    surface = FoldColors.Background,
    onSurface = FoldColors.Text,
    surfaceVariant = FoldColors.Card,
    onSurfaceVariant = FoldColors.Secondary,
    outline = FoldColors.CardStroke,
    error = FoldColors.Rose,
)

@Composable
fun FoldBridgeTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = FoldBridgeColorScheme,
        typography = Typography,
        content = content,
    )
}
