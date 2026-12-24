package com.yfremote.android

import android.app.Dialog
import android.content.Context
import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.media.projection.MediaProjectionManager
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.provider.Settings
import android.text.SpannableStringBuilder
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.InputMethodManager
import android.widget.CheckBox
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.core.content.ContextCompat
import com.google.zxing.BarcodeFormat
import com.journeyapps.barcodescanner.BarcodeEncoder
import com.yfremote.android.server.DevicePermission
import com.yfremote.android.server.models.PairedDeviceInfo
import com.yfremote.android.service.YFRemoteForegroundService
import java.net.Inet4Address
import java.net.NetworkInterface

// Bereich "Freigeben" der SetupActivity: Dienst, PIN, Rechte und Bildschirmfreigabe.

internal fun SetupActivity.sharePage(): View = column().apply {
    val root = this
    root.addView(
        card("Verbindung").apply {
            addressText = mutedText()
            addView(addressText)

            pinText = TextView(this@sharePage).apply {
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 44f)
                setTextColor(color(R.color.brand_text))
                typeface = mediumFont
                // Ziffern gleich breit, damit die PIN beim Wechsel nicht hin- und herspringt.
                fontFeatureSettings = "tnum"
                letterSpacing = 0.18f
                setPadding(0, dp(10), 0, dp(2))
            }
            addView(pinText)
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "QR-Code mit dem steuernden Gerät scannen oder die PIN in dessen Browser eingeben"
                    setPadding(0, 0, 0, dp(14))
                },
            )

            qrImage = ImageView(this@sharePage).apply {
                contentDescription = "QR-Code zum Verbinden"
                visibility = View.GONE
                // Weisse, abgerundete Flaeche: der Code braucht zum Scannen ohnehin hellen Grund.
                background = GradientDrawable().apply {
                    cornerRadius = dp(20).toFloat()
                    setColor(Color.WHITE)
                }
                setPadding(dp(8), dp(8), dp(8), dp(8))
                layoutParams = LinearLayout.LayoutParams(dp(QR_SIZE_DP + 16), dp(QR_SIZE_DP + 16)).apply {
                    gravity = Gravity.CENTER_HORIZONTAL
                    bottomMargin = dp(14)
                }
            }
            addView(qrImage)

            serviceStatus = statusRow()
            addView(serviceStatus.row)

            toggleButton = primaryButton("Dienst starten") { toggleService() }
            addView(toggleButton)
            addView(secondaryButton("PIN neu erzeugen") { regeneratePin() })

            screenShareStatus = statusRow()
            screenShareStatus.row.setPadding(0, dp(14), 0, dp(10))
            addView(screenShareStatus.row)
            screenShareButton = secondaryButton("Bildschirm freigeben") { toggleScreenShare() }
            addView(screenShareButton)
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Erlaubt verbundenen Geräten, den Bildschirm dieses Geräts im Tab „Bildschirm“ zu sehen."
                },
            )
        },
    )

    root.addView(
        card("Berechtigungen").apply {
            accessibilityStatus = statusRow()
            addView(accessibilityStatus.row)
            addView(
                secondaryButton("Bedienungshilfe aktivieren") {
                    startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                },
            )

            keyboardStatus = statusRow()
            keyboardStatus.row.setPadding(0, dp(14), 0, dp(10))
            addView(keyboardStatus.row)
            addView(
                secondaryButton("Tastatur aktivieren") {
                    startActivity(Intent(Settings.ACTION_INPUT_METHOD_SETTINGS))
                },
            )
            // Aktivieren allein genuegt nicht: Android tippt nur ueber die *ausgewaehlte* IME,
            // und die Auswahl geht nur ueber diesen System-Dialog.
            addView(
                secondaryButton("Tastatur auswählen") {
                    inputMethodManager().showInputMethodPicker()
                },
            )

            mediaAccessStatus = statusRow()
            mediaAccessStatus.row.setPadding(0, dp(14), 0, dp(10))
            addView(mediaAccessStatus.row)
            addView(
                secondaryButton("Benachrichtigungszugriff erlauben") {
                    startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                },
            )
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Optional: zeigt Titel, Interpret, Cover und Zeitleiste der laufenden " +
                        "Wiedergabe in der Fernbedienung. Andere Benachrichtigungen liest YFRemote nur mit " +
                        "„Benachrichtigungen senden“ in den Einstellungen."
                },
            )

            // Haeufigster Grund fuer eine dauerhaft inaktive Bedienungshilfe: die App wurde per
            // APK installiert, dann sperrt Android 13+ den Schalter als "eingeschraenkte
            // Einstellung".
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Bleibt ein Schalter in den Bedienungshilfen oder beim " +
                        "Benachrichtigungszugriff grau (per APK " +
                        "installiert): Einstellungen > Apps > YFRemote > Menü oben rechts > " +
                        "\"Eingeschränkte Einstellungen zulassen\"."
                    setPadding(0, dp(14), 0, 0)
                },
            )
        },
    )

    root.addView(
        card("Gekoppelte Geräte").apply {
            devicesContainer = column()
            addView(devicesContainer)
        },
    )
}

internal fun SetupActivity.regeneratePin() {
    YFRemoteForegroundService.instance?.pairing?.regeneratePin()
    refreshUi()
}

internal fun SetupActivity.toggleService() {
    if (YFRemoteForegroundService.isRunning) {
        startService(
            Intent(this, YFRemoteForegroundService::class.java)
                .setAction(YFRemoteForegroundService.ACTION_STOP),
        )
    } else {
        ContextCompat.startForegroundService(this, Intent(this, YFRemoteForegroundService::class.java))
    }
    refreshHandler.postDelayed({ refreshUi() }, 300)
}

@Suppress("DEPRECATION")
internal fun SetupActivity.toggleScreenShare() {
    val active = YFRemoteForegroundService.instance?.screenCapture?.isActive == true
    if (active) {
        startService(
            Intent(this, YFRemoteForegroundService::class.java)
                .setAction(YFRemoteForegroundService.ACTION_DISABLE_SCREEN_CAPTURE),
        )
        refreshHandler.postDelayed({ refreshUi() }, 300)
    } else {
        val manager = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
        startActivityForResult(manager.createScreenCaptureIntent(), SCREEN_CAPTURE_REQUEST)
    }
}

internal fun SetupActivity.showPermissionsDialog(device: PairedDeviceInfo) {
    val dialog = Dialog(this)
    val boxes = DevicePermission.entries.associateWith { permission ->
        CheckBox(this).apply {
            text = SpannableStringBuilder(permission.title).append("\n").append(
                permission.description,
                ForegroundColorSpan(color(R.color.brand_text_muted)),
                Spanned.SPAN_EXCLUSIVE_EXCLUSIVE,
            )
            isChecked = permission in device.permissions
            setTextColor(color(R.color.brand_text))
            buttonTintList = ColorStateList.valueOf(color(R.color.brand_accent))
            setPadding(dp(6), dp(8), 0, dp(8))
        }
    }
    showDialog(
        dialog,
        card("Berechtigungen").apply {
            addView(mutedText().apply { text = "Was \"${device.name}\" an diesem Gerät darf." })
            addView(
                ScrollView(this@showPermissionsDialog).apply {
                    addView(column().apply { boxes.values.forEach(::addView) })
                    // Schrumpft auf kleinen Displays, damit "Speichern" sichtbar bleibt.
                    layoutParams = LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT,
                        1f,
                    )
                },
            )
            addView(
                primaryButton("Speichern") {
                    val granted = boxes.filterValues { it.isChecked }.keys.toSet()
                    if (granted != device.permissions &&
                        YFRemoteForegroundService.instance?.setPermissions(device.id, granted) != true
                    ) {
                        Toast.makeText(this@showPermissionsDialog, "Rechte konnten nicht gespeichert werden.", Toast.LENGTH_LONG).show()
                    }
                    dialog.dismiss()
                    refreshUi()
                },
            )
            addView(secondaryButton("Abbrechen") { dialog.dismiss() })
        },
    )
}

// refreshUi laeuft alle 2 s - neu gezeichnet wird nur, wenn sich Adresse oder PIN geaendert haben.
internal fun SetupActivity.showQrCode(payload: String?) {
    if (payload == qrPayload) return
    qrPayload = payload
    qrImage.visibility = if (payload == null) View.GONE else View.VISIBLE
    if (payload != null) {
        qrImage.setImageBitmap(
            BarcodeEncoder().encodeBitmap(payload, BarcodeFormat.QR_CODE, dp(QR_SIZE_DP), dp(QR_SIZE_DP)),
        )
        qrImage.alpha = 0f
        qrImage.scaleX = 0.9f
        qrImage.scaleY = 0.9f
        qrImage.animate().alpha(1f).scaleX(1f).scaleY(1f).setDuration(450).setInterpolator(emphasized).start()
    }
}

// Settings.Secure statt nur der IME-Singleton-Instanz: Android erzeugt die IME erst, wenn sie
// als Tastatur ausgewaehlt ist und ein Textfeld den Fokus bekommt - vorher waere "inaktiv"
// irrefuehrend, obwohl der Nutzer alles richtig gemacht hat. "Aktiviert" und "ausgewaehlt" sind
// zwei getrennte Schritte, deshalb zwei Abfragen.
internal fun SetupActivity.isYFRemoteImeSelected(): Boolean =
    Settings.Secure.getString(contentResolver, Settings.Secure.DEFAULT_INPUT_METHOD)
        ?.startsWith("$packageName/") == true

// Nicht ueber Settings.Secure.ENABLED_INPUT_METHODS: der Key ist ab targetSdk 34 gesperrt und
// wirft eine SecurityException. InputMethodManager liefert dieselbe Liste offiziell.
internal fun SetupActivity.isYFRemoteImeEnabled(): Boolean =
    inputMethodManager().enabledInputMethodList.any { it.packageName == packageName }

internal fun SetupActivity.inputMethodManager() = getSystemService(Context.INPUT_METHOD_SERVICE) as InputMethodManager

// Die Gateway-Praeferenz von NetworkAddressService.cs passt hier nicht: Beim Hotspot hat gerade
// der Mobilfunk das Gateway, die Geraete kommen aber ueber das Hotspot-Netz. Deshalb zaehlt, ob
// ein Interface aktives WLAN/Ethernet oder Mobilfunk ist (Details bei lanAddresses).
@Suppress("DEPRECATION") // allNetworks: der Ersatz waere ein NetworkCallback fuer eine Momentaufnahme.
internal fun SetupActivity.networkAddresses(): List<String> = try {
    val connectivity = getSystemService(ConnectivityManager::class.java)
    fun interfaceOf(network: Network?) = network?.let { connectivity.getLinkProperties(it)?.interfaceName }
    fun hasTransport(network: Network?, transport: Int) =
        connectivity.getNetworkCapabilities(network)?.hasTransport(transport) == true

    val active = connectivity.activeNetwork
    val activeLan = interfaceOf(active).takeIf {
        hasTransport(active, NetworkCapabilities.TRANSPORT_WIFI) ||
            hasTransport(active, NetworkCapabilities.TRANSPORT_ETHERNET)
    }
    val cellular = connectivity.allNetworks
        .filter { hasTransport(it, NetworkCapabilities.TRANSPORT_CELLULAR) }
        .mapNotNull { interfaceOf(it) }
        .toSet()

    lanAddresses(
        NetworkInterface.getNetworkInterfaces().asSequence()
            .filter { it.isUp && !it.isLoopback }
            .flatMap { nic -> nic.inetAddresses.asSequence().filterIsInstance<Inet4Address>().map { nic.name to it } }
            .toList(),
        activeLan,
        cellular,
    )
} catch (e: Exception) {
    emptyList()
}

/** Adressen, unter denen andere Geraete im lokalen Netz dieses Handy erreichen. Die erste ist die
 *  wahrscheinlichste: zuerst das aktive WLAN/Ethernet, Mobilfunk zuletzt (Netzbetreiber vergeben
 *  oft ebenfalls 10.x.x.x), sonst private Adressen vor Tailscale & Co. in 100.64.0.0/10. Beim
 *  Hotspot ist Mobilfunk das aktive Netz, dann gewinnt die private Adresse des Hotspot-Interfaces.
 *  Danach folgen weitere private Nicht-Mobilfunk-Adressen, etwa der Hotspot neben dem WLAN. */
internal fun lanAddresses(
    candidates: List<Pair<String, Inet4Address>>,
    activeLanInterface: String?,
    cellularInterfaces: Set<String>,
): List<String> {
    val sorted = candidates.sortedWith(
        compareByDescending<Pair<String, Inet4Address>> { it.first == activeLanInterface }
            .thenBy { it.first in cellularInterfaces }
            .thenByDescending { it.second.isSiteLocalAddress },
    )
    val primary = sorted.firstOrNull() ?: return emptyList()
    val others = sorted.drop(1).filter { it.second.isSiteLocalAddress && it.first !in cellularInterfaces }
    return (listOf(primary) + others).mapNotNull { it.second.hostAddress }.distinct()
}
