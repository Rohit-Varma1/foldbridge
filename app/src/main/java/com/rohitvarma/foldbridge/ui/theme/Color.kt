package com.rohitvarma.foldbridge.ui.theme

import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color

// FoldBridge's dark-glass palette, shared with the Mac companion and the edge labels.
object FoldColors {
    val Background = Color(0xFF0A0E19)
    val Accent = Color(0xFF60A5FA)
    val Violet = Color(0xFFA78BFA)
    val Mint = Color(0xFF5CDBA3)
    val Amber = Color(0xFFFCC254)
    val Rose = Color(0xFFFA7585)
    val Card = Color.White.copy(alpha = 0.05f)
    val CardStroke = Color.White.copy(alpha = 0.09f)
    val Text = Color(0xFFF1F5F9)
    val Secondary = Color.White.copy(alpha = 0.66f)
    val Tertiary = Color.White.copy(alpha = 0.44f)
    val LabelFill = Color(0xD20F172A)

    val Gradient = Brush.linearGradient(listOf(Accent, Violet))
}
