package com.yfremote.android.server.models

import kotlinx.serialization.Serializable

@Serializable
data class ScreenMonitorInfo(
    val id: String,
    val width: Int,
    val height: Int,
    val primary: Boolean,
)

@Serializable
data class ScreenMonitorsResponse(
    val monitors: List<ScreenMonitorInfo>,
)
