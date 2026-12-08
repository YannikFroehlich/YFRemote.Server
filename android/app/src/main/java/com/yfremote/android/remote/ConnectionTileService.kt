package com.yfremote.android.remote

import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import com.yfremote.android.remote.RingListenerService.ConnectionState

// Schnellkachel "PC-Verbindung": schaltet die Hintergrundverbindung zum Sync-PC ein und aus, wie der
// Schalter in den App-Einstellungen. Langes Druecken oeffnet diese Einstellungen (ButtonPickerActivity).
class ConnectionTileService : TileService() {

    private val statusListener: () -> Unit = { show() }

    override fun onStartListening() {
        RingListenerService.listeners += statusListener
        show()
    }

    override fun onStopListening() {
        RingListenerService.listeners -= statusListener
    }

    override fun onClick() {
        RingListenerService.setEnabled(this, !RingListenerService.isEnabled(this))
        show()
    }

    private fun show() {
        val tile = qsTile ?: return
        val status = RingListenerService.currentStatus(this)
        tile.state = if (status.state == ConnectionState.DISABLED) Tile.STATE_INACTIVE else Tile.STATE_ACTIVE
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) tile.subtitle = subtitle(status)
        tile.updateTile()
    }

    companion object {
        fun subtitle(status: RingListenerService.Status): String = when (status.state) {
            ConnectionState.DISABLED -> "Aus"
            ConnectionState.NO_DEVICE -> "Kein PC gewählt"
            ConnectionState.CONNECTING -> "Verbinde …"
            ConnectionState.AUTH_REQUIRED -> "Neu koppeln"
            ConnectionState.CONNECTED -> status.deviceName.orEmpty()
        }
    }
}
