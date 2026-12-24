package com.yfremote.android

import android.app.Activity
import android.app.Dialog
import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.text.InputType
import android.util.Base64
import android.util.TypedValue
import android.view.DragEvent
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.webkit.WebStorage
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import androidx.core.view.ViewCompat
import com.google.zxing.integration.android.IntentIntegrator
import com.yfremote.android.remote.Discovery
import com.yfremote.android.remote.PinnedCa
import com.yfremote.android.remote.QrCode
import com.yfremote.android.remote.RemoteDevice
import com.yfremote.android.remote.RemoteDevices
import com.yfremote.android.remote.RemoteWebActivity
import com.yfremote.android.remote.RingListenerService
import com.yfremote.android.remote.WakeOnLan
import java.net.HttpURLConnection
import java.net.URL
import javax.net.ssl.HttpsURLConnection
import kotlin.concurrent.thread
import org.json.JSONObject

// Bereich "Steuern" der SetupActivity: gespeicherte und im Netzwerk gefundene Geraete.

internal fun SetupActivity.controlPage(): View = column().apply {
    addView(
        card("Geräte").apply {
            remoteContainer = column()
            addView(remoteContainer)
            addView(primaryButton("QR-Code scannen") { scanQrCode() })
            addView(secondaryButton("Adresse eingeben") { showAddDeviceDialog() })
        },
    )
    addView(
        card("USB-Kabel").apply {
            usbStatus = statusRow()
            addView(usbStatus.row)
            usbHint = mutedText().apply {
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                setPadding(0, 0, 0, dp(6))
            }
            addView(usbHint)
            usbConnectButton = primaryButton("Per USB verbinden") { openUsbRemote() }
            addView(usbConnectButton)
        },
    )
    addView(
        card("Im Netzwerk gefunden").apply {
            foundStatus = mutedText().apply {
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                setPadding(0, 0, 0, dp(6))
            }
            addView(foundStatus)
            foundContainer = column()
            addView(foundContainer)
            addView(secondaryButton("Erneut suchen") { searchNetwork() })
        },
    )
}

internal fun SetupActivity.showAddDeviceDialog() {
    val dialog = Dialog(this)
    val addressInput = textInput("IP-Adresse, z. B. 192.168.0.10").apply {
        inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
    }
    // Statt EditText.error, dessen Popup ebenfalls im grauen System-Look erscheint.
    val addressError = mutedText().apply {
        text = "Ungültige Adresse"
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
        setTextColor(color(R.color.brand_error))
        setPadding(dp(4), dp(6), 0, 0)
        visibility = View.GONE
    }
    val nameInput = textInput("Name (optional, sonst der Gerätename)")

    val connect = primaryButton("Verbinden") {
        val url = RemoteDevices.normalizeAddress(addressInput.text.toString())
        addressError.visibility = if (url == null) View.VISIBLE else View.GONE
        if (url == null) return@primaryButton
        val name = nameInput.text.toString().trim()
        val device = RemoteDevice(url, name.ifEmpty { url.substringAfter("://") }, named = name.isNotEmpty())
        remoteDevices.add(device)
        dialog.dismiss()
        openRemote(device)
    }
    val cancel = secondaryButton("Abbrechen") { dialog.dismiss() }

    showDialog(
        dialog,
        card("Gerät hinzufügen").apply {
            addView(
                mutedText().apply {
                    text = "Port ${RemoteDevices.DEFAULT_PORT}, falls keiner angegeben ist. " +
                        "Die PIN fragt das Gerät danach ab."
                    setPadding(0, 0, 0, dp(6))
                },
            )
            addView(addressInput)
            addView(addressError)
            addView(nameInput)
            addView(
                LinearLayout(this@showAddDeviceDialog).apply {
                    orientation = LinearLayout.HORIZONTAL
                    setPadding(0, dp(10), 0, 0)
                    addView(
                        cancel.apply {
                            layoutParams = LinearLayout.LayoutParams(0, dp(48), 1f).apply { rightMargin = dp(8) }
                        },
                    )
                    addView(connect.apply { layoutParams = LinearLayout.LayoutParams(0, dp(48), 1f) })
                },
            )
        },
    )
}

// IntentIntegrator ist zugunsten von ScanContract (AndroidX Activity Result API) veraltet -
// diese Activity kommt bewusst ohne AndroidX aus.
@Suppress("DEPRECATION")
internal fun SetupActivity.scanQrCode() {
    IntentIntegrator(this)
        .setDesiredBarcodeFormats(IntentIntegrator.QR_CODE)
        .setPrompt("QR-Code aus dem Tray-Menü des PCs oder aus \"Freigeben\" eines Handys scannen")
        .setBeepEnabled(false)
        .setOrientationLocked(false)
        .initiateScan()
}

// Bekanntes Geraet behaelt seinen Namen, nur die PIN (und bei HTTPS die CA) kommt neu dazu.
internal fun SetupActivity.addScannedRemote(qr: QrCode, ca: String?) {
    val known = remoteDevices.load().firstOrNull { it.url == qr.url }
    val device = known?.copy(ca = ca ?: known.ca)
        ?: RemoteDevice(qr.url, qr.url.substringAfter("://"), ca = ca)
    remoteDevices.add(device)
    openRemote(device, qr.pin)
}

// Die PIN im Fragment traegt der Web-Client selbst ins Kopplungsformular ein, wie beim QR-Code
// im Browser (getPairingPinFromHash) - das Fragment erreicht den Server nie.
internal fun SetupActivity.openRemote(device: RemoteDevice, pin: String? = null) {
    startActivity(
        Intent(this, RemoteWebActivity::class.java)
            .putExtra(RemoteWebActivity.EXTRA_URL, if (pin == null) device.url else "${device.url}/#pin=$pin")
            .putExtra(RemoteWebActivity.EXTRA_NAME, device.name)
            .putExtra(RemoteWebActivity.EXTRA_CA, device.ca),
    )
}

internal fun SetupActivity.removeRemote(device: RemoteDevice) {
    remoteDevices.remove(device.url)
    remoteStatus.remove(device.url)
    // Loescht das Pairing-Token im WebView, damit ein erneutes Hinzufuegen wieder die PIN
    // verlangt. Am Zielgeraet bleibt die Kopplung stehen, bis sie dort entfernt wird.
    WebStorage.getInstance().deleteOrigin(device.url)
    refreshUi()
}

internal fun SetupActivity.openUsbRemote() {
    val name = usbHealth?.optString("name").orEmpty().trim().ifEmpty { "PC" }
    openRemote(RemoteDevice(RemoteDevices.USB_URL, "$name (USB)"))
}

internal fun SetupActivity.refreshUsbCard() {
    val health = usbHealth
    val name = health?.optString("name").orEmpty().trim().ifEmpty { "PC" }
    val rendered = (health != null) to name
    if (rendered == renderedUsb) return
    renderedUsb = rendered

    if (health != null) {
        usbStatus.set("$name per USB bereit", color(R.color.brand_ok))
        usbHint.text = "Direkte Kabelverbindung ohne WLAN-Latenz · 127.0.0.1:${RemoteDevices.USB_PORT}"
        usbConnectButton.visibility = View.VISIBLE
    } else {
        usbStatus.set("Kein PC per USB verbunden", color(R.color.brand_text_muted))
        usbHint.text = "USB-Kabel einstecken und USB-Debugging aktivieren – der PC richtet die Verbindung automatisch ein."
        usbConnectButton.visibility = View.GONE
    }
}

internal fun SetupActivity.checkRemoteDevices(devices: List<RemoteDevice>) {
    if (!remoteCheckRunning.compareAndSet(false, true)) return

    remoteCheckExecutor.execute {
        try {
            // Kurzer Timeout fuer localhost: ohne USB-Tunnel lehnt Android sofort ab.
            usbHealth = fetchHealth(RemoteDevice(RemoteDevices.USB_URL, "USB"), timeoutMs = 400)
            for (device in devices) {
                val health = fetchHealth(device)
                remoteStatus[device.url] = health?.optString("platform") ?: OFFLINE
                val reportedName = health?.optString("name").orEmpty().trim()
                if (reportedName.isNotEmpty() && !device.named && reportedName != device.name) {
                    remoteDevices.setReportedName(device.url, reportedName)
                }
                val mac = health?.optString("macAddress").orEmpty()
                val wireless = health?.optBoolean("macAddressWireless") == true
                if (mac.isNotEmpty() && (mac != device.mac || wireless != device.macWireless)) {
                    remoteDevices.setMac(device.url, mac, wireless)
                }
            }
        } finally {
            remoteCheckRunning.set(false)
        }
    }
}

// /health ist ohne Kopplung erreichbar und nennt Plattform und MAC - reicht fuer "online".
// null heisst offline.
internal fun SetupActivity.fetchHealth(device: RemoteDevice, timeoutMs: Int = 1500): JSONObject? = try {
    (URL("${device.url}/health").openConnection() as HttpURLConnection).run {
        // HTTPS-Geraet: normale TLS-Pruefung, aber gegen seine gepinnte CA.
        if (this is HttpsURLConnection && device.ca != null) {
            sslSocketFactory = PinnedCa.sslContext(PinnedCa.parse(Base64.decode(device.ca, Base64.DEFAULT))).socketFactory
        }
        connectTimeout = timeoutMs
        readTimeout = timeoutMs
        try {
            if (responseCode == 200) JSONObject(inputStream.bufferedReader().readText()) else null
        } finally {
            disconnect()
        }
    }
} catch (e: Exception) {
    null
}

internal fun SetupActivity.wakeRemote(device: RemoteDevice) {
    val mac = device.mac ?: return
    remoteCheckExecutor.execute {
        val sent = runCatching { WakeOnLan.send(mac) }.getOrDefault(false)
        runOnUiThread {
            // Ueber WLAN wachen die meisten PCs nicht auf - gesendet wird trotzdem, manche koennen es.
            val text = when {
                !sent -> "Weckruf konnte nicht gesendet werden"
                device.macWireless -> "Weckruf an ${device.name} gesendet. Der PC hängt im WLAN - " +
                    "aufwecken klappt meist nur, wenn er per Kabel verbunden ist."
                else -> "Weckruf an ${device.name} gesendet"
            }
            Toast.makeText(
                this,
                text,
                if (device.macWireless) Toast.LENGTH_LONG else Toast.LENGTH_SHORT,
            ).show()
        }
    }
}

// Sucht per UDP-Broadcast (Discovery) nach weiteren YFRemote-Geraeten und fragt bei jedem
// /health nach Name und Plattform.
internal fun SetupActivity.searchNetwork() {
    if (!searchRunning.compareAndSet(false, true)) return
    foundStatus.text = "Suche im Netzwerk…"
    thread {
        val found = try {
            Discovery.search().map { url -> url to fetchHealth(RemoteDevice(url, url)) }
        } catch (e: Exception) {
            emptyList()
        }
        runOnUiThread {
            foundDevices = found
            lastSearch = System.currentTimeMillis()
            searchRunning.set(false)
            renderedFound = null
            refreshFound()
        }
    }
}

internal fun SetupActivity.refreshFound() {
    val saved = remoteDevices.load().map { it.url }.toSet()
    val shown = foundDevices.filter { it.first !in saved }
    val rendered = shown.map { it.first } to searchRunning.get()
    if (rendered == renderedFound) return
    renderedFound = rendered

    if (!searchRunning.get()) {
        foundStatus.text = when {
            lastSearch == 0L -> ""
            shown.isNotEmpty() -> "Tippe auf „Hinzufügen“, um ein Gerät in die Liste zu übernehmen."
            foundDevices.isEmpty() -> "Kein weiteres YFRemote-Gerät gefunden. Gastnetze und getrennte VLANs lassen die Suche nicht durch."
            else -> "Alle gefundenen Geräte sind schon in der Liste."
        }
    }

    foundContainer.removeAllViews()
    for ((url, health) in shown) {
        val address = url.substringAfter("://")
        val name = health?.optString("name").orEmpty().trim().ifEmpty { address }
        val platform = when (health?.optString("platform")) {
            "windows" -> "Windows"
            "linux" -> "Linux"
            "android" -> "Android"
            else -> null
        }
        foundContainer.addView(
            LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                setPadding(0, dp(6), 0, dp(6))
                addView(
                    column().apply {
                        layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
                        addView(
                            TextView(this@refreshFound).apply {
                                text = name
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 16f)
                                setTypeface(typeface, Typeface.BOLD)
                                setTextColor(color(R.color.brand_text))
                            },
                        )
                        addView(
                            mutedText().apply {
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                                text = listOfNotNull(address.takeIf { it != name }, platform).joinToString(" · ")
                            },
                        )
                    },
                )
                addView(
                    primaryButton("Hinzufügen") {
                        remoteDevices.add(RemoteDevice(url, name))
                        health?.let { remoteStatus[url] = it.optString("platform") }
                        refreshUi()
                    }.apply {
                        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(42))
                    },
                )
            },
        )
    }
}

internal fun SetupActivity.refreshRemoteDevices() {
    val devices = remoteDevices.load()
    // Nur pruefen, solange die Liste sichtbar ist - sonst laeuft im Hintergrund unnoetig Netzverkehr.
    if (remoteContainer.isShown) checkRemoteDevices(devices)
    if (remoteContainer.isShown && System.currentTimeMillis() - lastSearch > SEARCH_INTERVAL_MS) searchNetwork()
    refreshUsbCard()
    refreshFound()
    // Nur bei einer Aenderung neu aufbauen: refreshUi laeuft alle 2 s, und ein Tipp genau waehrend
    // des Neuaufbaus ging verloren ("Aufwecken", "Entfernen", Geraet oeffnen).
    val showSecure = prefs().getBoolean(KEY_DEVICE_TAB_SECURE, true)
    val syncTarget = if (RingListenerService.isEnabled(this)) RingListenerService.targetUrl(this) else null
    val rendered = listOf(devices, devices.map { remoteStatus[it.url] }, showSecure, syncTarget)
    // Waehrend des Ziehens nicht neu aufbauen: neue Zeilen bekaemen das Loslassen nicht mehr mit.
    if (rendered == renderedRemoteDevices || draggingRemote) return
    renderedRemoteDevices = rendered
    remoteContainer.removeAllViews()

    if (devices.isEmpty()) {
        remoteContainer.addView(
            mutedText().apply {
                text = "Noch kein Gerät hinzugefügt. Auf dem PC zeigt das Tray-Menü unter " +
                    "\"QR-Code zum Verbinden...\" den Code zum Scannen."
                setPadding(0, 0, 0, dp(6))
            },
        )
        return
    }

    // Derselbe PC steht oft zweimal da, ueber HTTP und HTTPS: in zwei Tabs bleibt die Liste
    // uebersichtlich. Gibt es nur eine Sorte, braeuchte es keinen Tab.
    val tabs = devices.any { it.secure } && devices.any { !it.secure }
    if (tabs) remoteContainer.addView(deviceTabs(showSecure))
    val shown = if (tabs) devices.filter { it.secure == showSecure } else devices
    for ((index, device) in shown.withIndex()) {
        val status = remoteStatus[device.url]
        val dot = View(this).apply {
            background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(
                    when (status) {
                        null -> color(R.color.brand_text_muted)
                        OFFLINE -> color(R.color.brand_error)
                        else -> color(R.color.brand_ok)
                    },
                )
            }
            layoutParams = LinearLayout.LayoutParams(dp(10), dp(10)).apply { rightMargin = dp(12) }
        }

        remoteContainer.addView(
            LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                // Ripple reicht etwas ueber den Text hinaus, der Text bleibt buendig mit der Karte.
                setPadding(dp(8), dp(8), dp(8), dp(8))
                layoutParams = LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.WRAP_CONTENT,
                ).apply {
                    leftMargin = -dp(8)
                    rightMargin = -dp(8)
                }
                background = RippleDrawable(
                    ColorStateList.valueOf(withAlpha(Color.WHITE, 0x1F)),
                    null,
                    GradientDrawable().apply {
                        cornerRadius = dp(16).toFloat()
                        setColor(Color.WHITE)
                    },
                )
                setOnClickListener { openRemote(device) }
                pressScale(0.98f)
                // Gedrueckt halten und auf ein anderes Geraet ziehen aendert die Reihenfolge.
                if (shown.size > 1) {
                    setOnLongClickListener { view ->
                        draggingRemote = view.startDragAndDrop(null, View.DragShadowBuilder(view), device.url, 0)
                        if (draggingRemote) view.alpha = 0.4f
                        draggingRemote
                    }
                }
                setOnDragListener { view, event -> dropOnRemote(view, event, device) }
                // Ziehen geht mit TalkBack nicht - dort dieselbe Aenderung als Aktion.
                shown.getOrNull(index - 1)?.let { above ->
                    ViewCompat.addAccessibilityAction(this, "Nach oben verschieben") { _, _ -> moveRemote(device, above) }
                }
                shown.getOrNull(index + 1)?.let { below ->
                    ViewCompat.addAccessibilityAction(this, "Nach unten verschieben") { _, _ -> moveRemote(device, below) }
                }

                addView(dot)
                addView(
                    column().apply {
                        layoutParams =
                            LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
                        addView(
                            TextView(this@refreshRemoteDevices).apply {
                                text = device.name
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 16f)
                                setTypeface(typeface, Typeface.BOLD)
                                setTextColor(color(R.color.brand_text))
                            },
                        )
                        addView(
                            mutedText().apply {
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                                // Adresse und HTTPS nur als Nebeninfo; solange kein Name bekannt ist,
                                // steht die Adresse schon oben.
                                text = listOfNotNull(
                                    remoteStatusText(status),
                                    "Sync-PC".takeIf { device.url == syncTarget },
                                    device.address.takeIf { it != device.name },
                                    "verschlüsselt".takeIf { device.secure },
                                ).joinToString(" · ")
                            },
                        )
                    },
                )
                if (status == OFFLINE && device.mac != null) {
                    addView(
                        secondaryButton("Aufwecken") { wakeRemote(device) }.apply {
                            layoutParams = LinearLayout.LayoutParams(
                                ViewGroup.LayoutParams.WRAP_CONTENT,
                                dp(42),
                            ).apply { rightMargin = dp(8) }
                        },
                    )
                }
                addView(
                    secondaryButton("Bearbeiten") { showEditDeviceDialog(device) }.apply {
                        layoutParams = LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT,
                            dp(42),
                        )
                    },
                )
            },
        )
    }
    if (shown.size > 1) {
        remoteContainer.addView(
            mutedText().apply {
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                text = "Gedrückt halten und ziehen, um die Reihenfolge zu ändern."
                setPadding(0, dp(6), 0, dp(6))
            },
        )
    }
}

internal fun SetupActivity.dropOnRemote(view: View, event: DragEvent, target: RemoteDevice): Boolean {
    val url = event.localState as? String ?: return false
    when (event.action) {
        DragEvent.ACTION_DRAG_ENTERED -> if (url != target.url) {
            view.foreground = GradientDrawable().apply {
                cornerRadius = dp(16).toFloat()
                setColor(withAlpha(color(R.color.brand_accent), 0x33))
            }
        }
        DragEvent.ACTION_DRAG_EXITED -> view.foreground = null
        DragEvent.ACTION_DROP -> {
            draggingRemote = false
            remoteDevices.load().firstOrNull { it.url == url }?.let { moveRemote(it, target) }
        }
        DragEvent.ACTION_DRAG_ENDED -> {
            view.foreground = null
            view.alpha = 1f
            // Losgelassen ausserhalb der Liste: kein DROP, die Reihenfolge bleibt.
            if (draggingRemote) {
                draggingRemote = false
                refreshRemoteDevices()
            }
        }
    }
    return true
}

internal fun SetupActivity.moveRemote(device: RemoteDevice, target: RemoteDevice): Boolean {
    remoteDevices.move(device.url, target.url)
    refreshRemoteDevices()
    return true
}

internal fun SetupActivity.deviceTabs(secureSelected: Boolean): View = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL
    setPadding(dp(4), dp(4), dp(4), dp(4))
    background = GradientDrawable().apply {
        cornerRadius = dp(24).toFloat()
        setColor(color(R.color.brand_surface_high))
    }
    layoutParams = LinearLayout.LayoutParams(
        ViewGroup.LayoutParams.MATCH_PARENT,
        ViewGroup.LayoutParams.WRAP_CONTENT,
    ).apply { bottomMargin = dp(10) }

    for ((label, secure) in listOf("Unverschlüsselt" to false, "Verschlüsselt" to true)) {
        val selected = secure == secureSelected
        addView(
            styledButton(
                label,
                GradientDrawable().apply {
                    setColor(if (selected) color(R.color.brand_accent) else Color.TRANSPARENT)
                },
                color(if (selected) R.color.brand_background else R.color.brand_text_muted),
            ) {
                prefs().edit().putBoolean(KEY_DEVICE_TAB_SECURE, secure).apply()
                refreshRemoteDevices()
            }.apply {
                isSelected = selected
                layoutParams = LinearLayout.LayoutParams(0, dp(40), 1f)
            },
        )
    }
}

// Umbenennen oder entfernen; ein leerer Name nimmt wieder den Namen, den das Geraet meldet.
internal fun SetupActivity.showEditDeviceDialog(device: RemoteDevice) {
    val dialog = Dialog(this)
    val nameInput = textInput("Name (leer = Gerätename)").apply {
        if (device.named) setText(device.name)
    }
    val save = primaryButton("Speichern") {
        remoteDevices.rename(device.url, nameInput.text.toString())
        // Ein geleerter Name soll gleich wieder den gemeldeten bekommen.
        renderedRemoteDevices = null
        dialog.dismiss()
        refreshUi()
    }
    val remove = secondaryButton("Entfernen") {
        dialog.dismiss()
        removeRemote(device)
    }

    showDialog(
        dialog,
        card("Gerät bearbeiten").apply {
            addView(
                mutedText().apply {
                    text = listOfNotNull(device.address, "verschlüsselt (HTTPS)".takeIf { device.secure })
                        .joinToString(" · ")
                    setPadding(0, 0, 0, dp(6))
                },
            )
            addView(nameInput)
            addView(
                LinearLayout(this@showEditDeviceDialog).apply {
                    orientation = LinearLayout.HORIZONTAL
                    setPadding(0, dp(10), 0, 0)
                    addView(
                        remove.apply {
                            layoutParams = LinearLayout.LayoutParams(0, dp(48), 1f).apply { rightMargin = dp(8) }
                        },
                    )
                    addView(save.apply { layoutParams = LinearLayout.LayoutParams(0, dp(48), 1f) })
                },
            )
        },
    )
}

internal fun SetupActivity.remoteStatusText(status: String?): String = when (status) {
    null -> "Prüfe..."
    OFFLINE -> "Offline"
    "windows" -> "Online, Windows-PC"
    "linux" -> "Online, Linux-PC"
    "android" -> "Online, Android-Gerät"
    else -> "Online"
}
