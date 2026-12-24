package com.yfremote.android

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.provider.Settings
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.TextView
import com.yfremote.android.bluetooth.BluetoothGamepad
import com.yfremote.android.bluetooth.GamepadActivity

// Bereich "Controller" der SetupActivity: Handy als Bluetooth-Controller.

internal fun SetupActivity.gamepadPage(): View = column().also { gamepadPageView = it }.apply {
    addView(
        card("Bluetooth-Controller").apply {
            gamepadStatus = statusRow()
            addView(gamepadStatus.row)
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Das Handy meldet sich per Bluetooth als Controller an, etwa an einem " +
                        "Android-Gerät oder PC. Dort ist keine App nötig. Designs und Editor wie im " +
                        "Controller-Modus der Fernbedienung, ohne Vibration."
                    setPadding(0, 0, 0, dp(6))
                },
            )
            addView(
                primaryButton("Controller öffnen") {
                    startActivity(Intent(this@gamepadPage, GamepadActivity::class.java))
                },
            )
        },
    )
    addView(
        card("Zielgerät").apply {
            gamepadDevices = column()
            addView(gamepadDevices)
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Neues Gerät: in den Bluetooth-Einstellungen mit diesem Handy koppeln " +
                        "und hier verbinden. Oder das Handy sichtbar machen und am Zielgerät nach " +
                        "Bluetooth-Geräten suchen."
                    setPadding(0, dp(10), 0, 0)
                },
            )
            addView(
                secondaryButton("Bluetooth-Einstellungen") {
                    startActivity(Intent(Settings.ACTION_BLUETOOTH_SETTINGS))
                },
            )
            addView(secondaryButton("Sichtbar machen") { makeDiscoverable() })
        },
    )
}

// Geraetenamen lesen braucht BLUETOOTH_CONNECT - geprueft ueber hasBluetoothPermissions().
@SuppressLint("MissingPermission")
internal fun SetupActivity.refreshGamepad() {
    gamepadDevices.removeAllViews()

    if (!BluetoothGamepad.isSupported(this)) {
        gamepadStatus.set("Braucht Android 9 und Bluetooth", color(R.color.brand_error))
        return
    }
    if (!hasBluetoothPermissions()) {
        gamepadStatus.set("Bluetooth-Berechtigung fehlt", color(R.color.brand_warn))
        gamepadDevices.addView(primaryButton("Berechtigung erteilen") { requestBluetoothPermissions() })
        return
    }
    if (!BluetoothGamepad.isEnabled(this)) {
        gamepadStatus.set("Bluetooth ist ausgeschaltet", color(R.color.brand_error))
        return
    }

    BluetoothGamepad.start(this)
    val host = BluetoothGamepad.host
    when (BluetoothGamepad.state) {
        BluetoothGamepad.State.CONNECTED ->
            gamepadStatus.set("Verbunden mit ${host?.name ?: "Gerät"}", color(R.color.brand_ok))
        BluetoothGamepad.State.CONNECTING -> gamepadStatus.set("Verbinde...", color(R.color.brand_warn))
        BluetoothGamepad.State.READY -> gamepadStatus.set("Bereit, nicht verbunden", color(R.color.brand_warn))
        BluetoothGamepad.State.FAILED ->
            gamepadStatus.set("Anmeldung als Controller fehlgeschlagen", color(R.color.brand_error))
        else -> gamepadStatus.set("Starte...", color(R.color.brand_text_muted))
    }

    // Das verbundene Geraet zuerst, damit "Trennen" ohne Scrollen erreichbar ist.
    val devices = BluetoothGamepad.bondedDevices(this).sortedByDescending { it == host }
    if (devices.isEmpty()) {
        gamepadDevices.addView(mutedText().apply { text = "Noch kein Bluetooth-Gerät gekoppelt." })
    }
    for (device in devices) {
        val connected = device == host
        gamepadDevices.addView(
            LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                if (connected) {
                    // Gruen hinterlegt wie der Status-Punkt, damit das aktive Zielgeraet auffaellt.
                    val ok = color(R.color.brand_ok)
                    background = GradientDrawable().apply {
                        cornerRadius = dp(16).toFloat()
                        setColor(withAlpha(ok, 0x26))
                        setStroke(dp(1), withAlpha(ok, 0x80))
                    }
                    setPadding(dp(12), dp(6), dp(8), dp(6))
                    layoutParams = LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT,
                    ).apply { bottomMargin = dp(6) }
                } else {
                    setPadding(0, dp(4), 0, dp(4))
                }
                addView(
                    column().apply {
                        layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
                        addView(
                            TextView(this@refreshGamepad).apply {
                                text = device.name ?: device.address
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
                                setTextColor(color(R.color.brand_text))
                                if (connected) setTypeface(null, Typeface.BOLD)
                            },
                        )
                        if (connected) {
                            addView(
                                TextView(this@refreshGamepad).apply {
                                    text = "Verbunden"
                                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                                    setTextColor(color(R.color.brand_ok))
                                },
                            )
                        }
                    },
                )
                addView(
                    secondaryButton(if (connected) "Trennen" else "Verbinden") {
                        if (connected) BluetoothGamepad.disconnect() else BluetoothGamepad.connect(device)
                    }.apply {
                        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(42))
                    },
                )
            },
        )
    }
}

// Ab Android 12 Laufzeit-Berechtigungen; davor reichen die im Manifest.
internal fun SetupActivity.bluetoothPermissions(): Array<String> =
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
        arrayOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_ADVERTISE)
    } else {
        emptyArray()
    }

internal fun SetupActivity.hasBluetoothPermissions(): Boolean =
    bluetoothPermissions().all { checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }

internal fun SetupActivity.requestBluetoothPermissions() = requestPermissions(bluetoothPermissions(), BLUETOOTH_REQUEST)

internal fun SetupActivity.makeDiscoverable() {
    if (!hasBluetoothPermissions()) return requestBluetoothPermissions()
    startActivity(
        Intent(BluetoothAdapter.ACTION_REQUEST_DISCOVERABLE)
            .putExtra(BluetoothAdapter.EXTRA_DISCOVERABLE_DURATION, 120),
    )
}
