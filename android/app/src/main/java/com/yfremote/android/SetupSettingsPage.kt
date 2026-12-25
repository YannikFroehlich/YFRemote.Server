package com.yfremote.android

import android.app.Dialog
import android.app.PendingIntent
import android.content.Intent
import android.content.pm.PackageInstaller
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.Uri
import android.os.SystemClock
import android.provider.Settings
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.Button
import android.widget.CheckBox
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.core.app.NotificationManagerCompat
import com.yfremote.android.accessibility.YFRemoteAccessibilityService
import com.yfremote.android.remote.RingListenerService
import com.yfremote.android.update.fetchLatestRelease
import com.yfremote.android.update.installRelease
import com.yfremote.android.update.isNewerVersion
import kotlin.concurrent.thread

// Einstellungen der SetupActivity samt App-Update.

internal fun SetupActivity.settingsPage(): View = column().apply {
    val connectionStatus = statusRow()
    val syncDevicesContainer = column()
    lateinit var toggleSyncButton: Button
    lateinit var optionsCard: View
    val notifications = statusRow()
    val clipboard = statusRow()
    lateinit var notificationsButton: Button
    lateinit var clipboardButton: Button

    addView(
        card("Synchronisierter PC").apply {
            addView(connectionStatus.row)
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Hält eine dauerhafte Verbindung zu genau einem PC für Zwischenablage, " +
                        "Handy-Benachrichtigungen, Meldungen vom PC, Akkustand und „Gerät klingeln lassen“. Eine dauerhafte " +
                        "Benachrichtigung zeigt jederzeit, welcher PC verbunden ist. Das Öffnen eines anderen " +
                        "PCs unter „Steuern“ ändert diese Auswahl nicht."
                    setPadding(0, 0, 0, dp(12))
                },
            )
            addView(syncDevicesContainer)
            toggleSyncButton = secondaryButton("") {
                RingListenerService.setEnabled(
                    this@settingsPage,
                    !RingListenerService.isEnabled(this@settingsPage),
                )
                renderedSyncDevices = null
                renderedRemoteDevices = null
                showBackgroundOptions()
                refreshRemoteDevices()
            }
            addView(toggleSyncButton)
        },
    )

    optionsCard = card("Teilen & Benachrichtigungen").apply {
        addView(clipboard.row)
        clipboardButton = secondaryButton("") {
            val enable = !RingListenerService.syncsClipboard(this@settingsPage)
            RingListenerService.setSyncsClipboard(this@settingsPage, enable)
            if (enable && YFRemoteAccessibilityService.instance == null) {
                startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
            }
            showBackgroundOptions()
        }
        addView(clipboardButton)
        addView(
            mutedText().apply {
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                text = "Am PC Kopiertes (Text und Bilder) landet sofort auf dem Handy („Am PC kopiert“). " +
                    "Andersherum geht es still an den PC, sobald du auf „Kopieren“ tippst - dafür braucht " +
                    "YFRemote die Bedienungshilfe, weil Android das Lesen der Zwischenablage im Hintergrund " +
                    "sperrt. Kopieren per Tastenkürzel bemerkt sie nicht."
                setPadding(0, dp(10), 0, 0)
            },
        )

        notifications.row.setPadding(0, dp(16), 0, dp(10))
        addView(notifications.row)
        notificationsButton = secondaryButton("") {
            val enable = !RingListenerService.forwardsNotifications(this@settingsPage)
            RingListenerService.setForwardsNotifications(this@settingsPage, enable)
            if (enable && !NotificationManagerCompat.getEnabledListenerPackages(this@settingsPage).contains(packageName)) {
                startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
            }
            showBackgroundOptions()
        }
        addView(notificationsButton)
        addView(secondaryButton("Apps auswählen") { showNotificationAppsDialog() })
        addView(
            mutedText().apply {
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                text = "Akkustand und „Gerät klingeln lassen“ laufen automatisch über denselben PC."
                setPadding(0, dp(12), 0, 0)
            },
        )
    }
    addView(optionsCard)

    fun show() {
        val on = RingListenerService.isEnabled(this@settingsPage)
        val status = RingListenerService.currentStatus(this@settingsPage)
        when (status.state) {
            RingListenerService.ConnectionState.CONNECTED ->
                connectionStatus.set("Verbunden mit ${status.deviceName}", color(R.color.brand_ok))
            RingListenerService.ConnectionState.CONNECTING ->
                connectionStatus.set("Verbinde mit ${status.deviceName} …", color(R.color.brand_warn))
            RingListenerService.ConnectionState.AUTH_REQUIRED ->
                connectionStatus.set("${status.deviceName}: unter „Steuern“ öffnen", color(R.color.brand_warn))
            RingListenerService.ConnectionState.NO_DEVICE ->
                connectionStatus.set("Kein PC gewählt", color(R.color.brand_warn))
            RingListenerService.ConnectionState.DISABLED ->
                connectionStatus.set("Aus", color(R.color.brand_text_muted))
        }
        toggleSyncButton.text = if (on) "Verbindung ausschalten" else "Verbindung einschalten"
        optionsCard.visibility = if (on) View.VISIBLE else View.GONE

        val forwards = RingListenerService.forwardsNotifications(this@settingsPage)
        val listener = NotificationManagerCompat.getEnabledListenerPackages(this@settingsPage).contains(packageName)
        when {
            !forwards -> notifications.set("Benachrichtigungen an PC: aus", color(R.color.brand_text_muted))
            listener -> notifications.set("Benachrichtigungen an PC: an", color(R.color.brand_ok))
            else -> notifications.set("Benachrichtigungen an PC: Zugriff fehlt", color(R.color.brand_warn))
        }
        notificationsButton.text = if (forwards) "Nicht mehr senden" else "Benachrichtigungen senden"

        val syncs = RingListenerService.syncsClipboard(this@settingsPage)
        when {
            !syncs -> clipboard.set("Zwischenablage: aus", color(R.color.brand_text_muted))
            YFRemoteAccessibilityService.instance != null -> clipboard.set("Zwischenablage: an", color(R.color.brand_ok))
            else -> clipboard.set("Zwischenablage: nur PC → Handy", color(R.color.brand_warn))
        }
        clipboardButton.text = if (syncs) "Abgleich ausschalten" else "Zwischenablage abgleichen"

        val devices = remoteDevices.load()
        val selectedUrl = status.deviceUrl ?: RingListenerService.targetUrl(this@settingsPage)
        val tokens = devices.map { remoteDevices.token(it.url) != null }
        val rendered = listOf(devices, tokens, selectedUrl, status)
        if (rendered == renderedSyncDevices) return
        renderedSyncDevices = rendered
        syncDevicesContainer.removeAllViews()

        if (devices.isEmpty()) {
            syncDevicesContainer.addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = "Noch kein PC hinzugefügt. Füge zuerst unter „Steuern“ einen PC per QR-Code oder Adresse hinzu."
                    setPadding(0, 0, 0, dp(6))
                },
            )
            return
        }

        for ((index, device) in devices.withIndex()) {
            val hasToken = tokens[index]
            val selected = device.url == selectedUrl
            val connected = selected && status.state == RingListenerService.ConnectionState.CONNECTED
            val highlight = if (connected) color(R.color.brand_ok) else color(R.color.brand_accent)

            val radio = FrameLayout(this@settingsPage).apply {
                background = GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setStroke(dp(2), if (selected) highlight else color(R.color.brand_text_muted))
                }
                layoutParams = LinearLayout.LayoutParams(dp(20), dp(20)).apply { rightMargin = dp(12) }
                if (selected) {
                    addView(
                        View(this@settingsPage).apply {
                            background = GradientDrawable().apply {
                                shape = GradientDrawable.OVAL
                                setColor(highlight)
                            }
                            layoutParams = FrameLayout.LayoutParams(dp(10), dp(10), Gravity.CENTER)
                        },
                    )
                }
            }

            val subtext = when {
                connected -> listOfNotNull(
                    "Verbunden",
                    device.address.takeIf { it != device.name },
                    "verschlüsselt".takeIf { device.secure },
                ).joinToString(" · ")
                selected && status.state == RingListenerService.ConnectionState.CONNECTING -> listOfNotNull(
                    "Verbinde …",
                    device.address.takeIf { it != device.name },
                ).joinToString(" · ")
                selected && status.state == RingListenerService.ConnectionState.AUTH_REQUIRED ->
                    "Erst unter „Steuern“ einmal öffnen"
                !hasToken -> listOfNotNull(
                    "Erst unter „Steuern“ öffnen",
                    device.address.takeIf { it != device.name },
                ).joinToString(" · ")
                else -> listOfNotNull(
                    device.address.takeIf { it != device.name },
                    "verschlüsselt".takeIf { device.secure },
                ).joinToString(" · ")
            }

            syncDevicesContainer.addView(
                LinearLayout(this@settingsPage).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                    setPadding(dp(12), dp(10), dp(12), dp(10))
                    layoutParams = LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT,
                    ).apply { bottomMargin = dp(8) }
                    val rowShape = GradientDrawable().apply {
                        cornerRadius = dp(16).toFloat()
                        if (selected) {
                            setColor(withAlpha(highlight, 0x22))
                            setStroke(dp(1), withAlpha(highlight, 0x80))
                        } else {
                            setColor(color(R.color.brand_surface_high))
                            setStroke(dp(1), color(R.color.brand_surface_stroke))
                        }
                    }
                    background = RippleDrawable(
                        ColorStateList.valueOf(withAlpha(Color.WHITE, 0x1F)),
                        rowShape,
                        GradientDrawable().apply {
                            cornerRadius = dp(16).toFloat()
                            setColor(Color.WHITE)
                        },
                    )
                    setOnClickListener {
                        RingListenerService.setTargetUrl(this@settingsPage, device.url)
                        if (!RingListenerService.isEnabled(this@settingsPage)) {
                            RingListenerService.setEnabled(this@settingsPage, true)
                        }
                        renderedSyncDevices = null
                        renderedRemoteDevices = null
                        show()
                        refreshRemoteDevices()
                    }
                    pressScale(0.98f)

                    addView(radio)
                    addView(
                        column().apply {
                            layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
                            addView(
                                TextView(this@settingsPage).apply {
                                    text = device.name
                                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
                                    setTextColor(color(R.color.brand_text))
                                    if (selected) setTypeface(null, Typeface.BOLD)
                                },
                            )
                            if (subtext.isNotEmpty()) {
                                addView(
                                    TextView(this@settingsPage).apply {
                                        text = subtext
                                        setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                                        setTextColor(
                                            when {
                                                connected -> color(R.color.brand_ok)
                                                selected && status.state == RingListenerService.ConnectionState.AUTH_REQUIRED ->
                                                    color(R.color.brand_warn)
                                                else -> color(R.color.brand_text_muted)
                                            },
                                        )
                                    },
                                )
                            }
                        },
                    )
                },
            )
        }
    }
    showBackgroundOptions = ::show
    show()
}

internal fun SetupActivity.updateCard(): View = card("Update verfügbar").also { updateCard = it }.apply {
    visibility = View.GONE
    updateText = mutedText()
    addView(updateText)
    updateButton = primaryButton("Installieren") { installUpdate() }
    addView(updateButton)
}

// Wie der Tray unter Windows: beim Start und danach alle 6 Stunden, solange die App offen ist.
internal fun SetupActivity.checkForUpdate() {
    val current = packageManager.getPackageInfo(packageName, 0).versionName.orEmpty()
    if (current.contains("-dev", ignoreCase = true)) return
    val now = SystemClock.elapsedRealtime()
    if (lastUpdateCheck != 0L && now - lastUpdateCheck < UPDATE_CHECK_INTERVAL_MS) return
    lastUpdateCheck = now
    remoteCheckExecutor.execute {
        val release = try {
            fetchLatestRelease()
        } catch (e: Exception) {
            null
        }
        if (release != null && isNewerVersion(release.version, current)) {
            runOnUiThread {
                availableUpdate = release
                updateText.text = "Version ${release.version} ist da (installiert: $current)."
                updateCard.visibility = View.VISIBLE
            }
        }
    }
}

internal fun SetupActivity.installUpdate() {
    val release = availableUpdate ?: return
    // Einmalig: Android verlangt fuer YFRemote die Freigabe "Unbekannte Apps installieren".
    if (!packageManager.canRequestPackageInstalls()) {
        installAfterPermission = true
        startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName")))
        return
    }
    updateButton.isEnabled = false
    updateButton.text = "Wird geladen …"
    // MUTABLE: PackageInstaller traegt Status und Bestaetigungs-Intent als Extras ein.
    val status = PendingIntent.getActivity(
        this,
        0,
        Intent(this, SetupActivity::class.java)
            .setAction(ACTION_UPDATE_STATUS)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
        PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE,
    )
    thread {
        try {
            installRelease(this, release, status)
        } catch (e: Exception) {
            runOnUiThread { updateFailed("Download fehlgeschlagen.") }
        }
    }
}

// Bei Erfolg beendet Android die App fuer das Update; hier landen nur Rueckfrage und Fehler.
internal fun SetupActivity.handleUpdateStatus(intent: Intent?) {
    if (intent?.action != ACTION_UPDATE_STATUS) return
    when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
        PackageInstaller.STATUS_PENDING_USER_ACTION ->
            @Suppress("DEPRECATION")
            intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)?.let { startActivity(it) }
        PackageInstaller.STATUS_SUCCESS -> Unit
        PackageInstaller.STATUS_FAILURE_ABORTED -> updateFailed("Installation abgebrochen.")
        else -> updateFailed(
            "Update fehlgeschlagen: ${intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: "unbekannter Fehler"}",
        )
    }
}

internal fun SetupActivity.updateFailed(message: String) {
    if (availableUpdate == null) return
    updateText.text = message
    updateButton.isEnabled = true
    updateButton.text = "Erneut versuchen"
}

// Nur Apps, die schon benachrichtigt haben: alle installierten waeren eine lange Liste voller Apps,
// die nie etwas melden.
internal fun SetupActivity.showNotificationAppsDialog() {
    val dialog = Dialog(this)
    val apps = RingListenerService.notifyingApps(this)
        .map { app -> app to runCatching { packageManager.getApplicationLabel(packageManager.getApplicationInfo(app, 0)).toString() }.getOrDefault(app) }
        .sortedBy { it.second.lowercase() }
    val list = column()
    for ((app, label) in apps) {
        list.addView(
            CheckBox(this).apply {
                text = label
                isChecked = !RingListenerService.isAppMuted(this@showNotificationAppsDialog, app)
                setTextColor(color(R.color.brand_text))
                buttonTintList = ColorStateList.valueOf(color(R.color.brand_accent))
                setPadding(dp(6), dp(10), 0, dp(10))
                setOnCheckedChangeListener { _, checked -> RingListenerService.setAppMuted(this@showNotificationAppsDialog, app, !checked) }
            },
        )
    }
    showDialog(
        dialog,
        card("Apps auswählen").apply {
            addView(
                mutedText().apply {
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    text = if (apps.isEmpty()) {
                        "Noch keine App hat etwas gemeldet. Jede App, die eine Benachrichtigung zeigt, erscheint hier."
                    } else {
                        "Nur angehakte Apps senden ihre Benachrichtigungen an den PC. Neue Apps sind angehakt."
                    }
                    setPadding(0, 0, 0, dp(8))
                },
            )
            addView(
                ScrollView(this@showNotificationAppsDialog).apply {
                    addView(list)
                    layoutParams = LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        if (apps.size > 6) dp(360) else ViewGroup.LayoutParams.WRAP_CONTENT,
                    )
                },
            )
            addView(primaryButton("Fertig") { dialog.dismiss() })
        },
    )
}
