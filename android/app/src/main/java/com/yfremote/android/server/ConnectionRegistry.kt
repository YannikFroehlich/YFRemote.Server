package com.yfremote.android.server

import io.ktor.websocket.CloseReason
import io.ktor.websocket.Frame
import io.ktor.websocket.close
import io.ktor.server.websocket.DefaultWebSocketServerSession
import kotlinx.coroutines.launch

// Android-Aequivalent zu WebSockets/WebSocketConnectionRegistry.cs: erlaubt es, offene /ws-
// Verbindungen eines Geraets gezielt zu schliessen (z.B. beim Entkoppeln in der Setup-UI).
// onAllClosed laeuft, sobald die letzte Verbindung endet - auf dem Thread dieser Verbindung.
class ConnectionRegistry(private val onAllClosed: () -> Unit = {}) {
    private val lock = Any()
    private val connectionsByDeviceId = mutableMapOf<String, MutableList<DefaultWebSocketServerSession>>()
    private val permissionsBySession = mutableMapOf<DefaultWebSocketServerSession, Set<DevicePermission>>()

    // permissions gilt fuer die ganze Verbindung - eine Aenderung schliesst sie (siehe setPermissions).
    fun register(
        deviceId: String,
        session: DefaultWebSocketServerSession,
        permissions: Set<DevicePermission>,
    ): AutoCloseable {
        synchronized(lock) {
            connectionsByDeviceId.getOrPut(deviceId) { mutableListOf() }.add(session)
            permissionsBySession[session] = permissions
        }
        return AutoCloseable {
            val allClosed = synchronized(lock) {
                val sessions = connectionsByDeviceId[deviceId] ?: return@synchronized false
                if (!sessions.remove(session)) return@synchronized false
                permissionsBySession.remove(session)
                if (sessions.isEmpty()) connectionsByDeviceId.remove(deviceId)
                connectionsByDeviceId.isEmpty()
            }
            if (allClosed) onAllClosed()
        }
    }

    fun isConnected(deviceId: String): Boolean = synchronized(lock) { connectionsByDeviceId.containsKey(deviceId) }

    // Nicht suspend, damit auch die Setup-UI (Main-Thread, ohne Coroutine) entkoppeln kann -
    // jede Session schliesst sich in ihrem eigenen Scope.
    fun closeConnections(deviceId: String) {
        val sessions = synchronized(lock) { connectionsByDeviceId[deviceId]?.toList() } ?: return
        sessions.forEach { session ->
            session.launch {
                runCatching { session.close(CloseReason(CloseReason.Codes.NORMAL, "Device unpaired.")) }
            }
        }
    }

    // Ungefragte Server-Nachricht (z.B. ein Datei-Angebot) an alle Verbindungen mit dem Recht. send()
    // geht in den Ausgangs-Channel der Session und darf deshalb parallel zur Antwortschleife laufen.
    fun broadcast(text: String, required: DevicePermission) {
        val sessions = synchronized(lock) {
            connectionsByDeviceId.values.flatten().filter { required in permissionsBySession[it].orEmpty() }
        }
        sessions.forEach { session ->
            session.launch { runCatching { session.send(Frame.Text(text)) } }
        }
    }
}
