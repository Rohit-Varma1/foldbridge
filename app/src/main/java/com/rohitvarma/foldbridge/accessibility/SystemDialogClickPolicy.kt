package com.rohitvarma.foldbridge.accessibility

internal data class SystemClickTargetRank(
    val depth: Int,
    val area: Long,
)

internal fun SystemClickTargetRank.isPreferredOver(other: SystemClickTargetRank?): Boolean =
    other == null ||
        depth > other.depth ||
        (depth == other.depth && area < other.area)

internal fun shouldPreferSystemNodeClick(
    isSystemWindow: Boolean,
    packageName: String?,
): Boolean {
    if (isSystemWindow) return true
    val normalized = packageName?.lowercase() ?: return false
    return normalized == "android" ||
        normalized.endsWith(".packageinstaller") ||
        normalized.endsWith(".permissioncontroller") ||
        normalized.endsWith(".systemui")
}
