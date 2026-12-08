package com.yfremote.android.server

// Wie Services/RemoteActionSession.cs: Zustand einer /ws-Verbindung. permissions setzt
// Routes.kt vor jeder Nachricht neu; systemStats schaltet der Client mit {"type":"systemStats","enabled"} um.
class RemoteActionSession(@Volatile var permissions: Set<DevicePermission>) {
    @Volatile
    var systemStats = false
}
