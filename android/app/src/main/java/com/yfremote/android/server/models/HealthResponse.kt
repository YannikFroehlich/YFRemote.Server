package com.yfremote.android.server.models

import kotlinx.serialization.Serializable

// Spiegelt Models/HealthResponse.cs; name ist der Geraetename aus den Einstellungen.
// screen ohne Default-Wert, weil KtorServer encodeDefaults = false nutzt.
@Serializable
data class HealthResponse(
    val status: String,
    val service: String,
    val platform: String,
    val name: String,
    val screen: Boolean,
)
