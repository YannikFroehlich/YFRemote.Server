package com.yfremote.android

import android.Manifest
import android.animation.LayoutTransition
import android.animation.ValueAnimator
import android.annotation.SuppressLint
import android.app.Activity
import android.app.Dialog
import android.app.PendingIntent
import android.bluetooth.BluetoothAdapter
import android.content.Intent
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.InsetDrawable
import android.graphics.drawable.LayerDrawable
import android.graphics.drawable.RippleDrawable
import android.graphics.drawable.StateListDrawable
import android.media.projection.MediaProjectionManager
import android.net.ConnectivityManager
import android.net.Uri
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.Settings
import android.text.InputType
import android.text.SpannableStringBuilder
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.util.Base64
import android.util.TypedValue
import android.view.DragEvent
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.Window
import android.view.WindowManager
import android.view.animation.OvershootInterpolator
import android.view.animation.PathInterpolator
import android.view.inputmethod.InputMethodManager
import android.widget.FrameLayout
import android.webkit.WebStorage
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import com.google.zxing.BarcodeFormat
import com.google.zxing.integration.android.IntentIntegrator
import com.journeyapps.barcodescanner.BarcodeEncoder
import com.yfremote.android.accessibility.YFRemoteAccessibilityService
import com.yfremote.android.bluetooth.BluetoothGamepad
import com.yfremote.android.bluetooth.GamepadActivity
import com.yfremote.android.ime.YFRemoteInputMethodService
import com.yfremote.android.remote.Discovery
import com.yfremote.android.remote.PinnedCa
import com.yfremote.android.remote.QrCode
import com.yfremote.android.remote.RemoteDevice
import com.yfremote.android.remote.RemoteDevices
import com.yfremote.android.remote.RemoteWebActivity
import com.yfremote.android.remote.RingListenerService
import com.yfremote.android.remote.WakeOnLan
import com.yfremote.android.server.DevicePermission
import com.yfremote.android.server.KtorServer
import com.yfremote.android.server.models.PairedDeviceInfo
import com.yfremote.android.service.YFRemoteForegroundService
import com.yfremote.android.update.AppRelease
import com.yfremote.android.update.fetchLatestRelease
import com.yfremote.android.update.installRelease
import com.yfremote.android.update.isNewerVersion
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.URL
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.HttpsURLConnection
import kotlin.concurrent.thread
import org.json.JSONObject

// Android-Aequivalent zu TrayApplicationContext (Windows) - PIN-Anzeige, gekoppelte Geraete,
// Links zu den zwei manuell zu erteilenden Berechtigungen, Start/Stopp fuer den Dienst (siehe
// PLAN.md, Stufe 5). Bewusst ohne AndroidX-UI-Toolkit (RecyclerView, Compose, Material) -
// programmatisch gebaute Views mit den Farben aus res/values/colors.xml.
class SetupActivity : Activity() {

    private lateinit var addressText: TextView
    private lateinit var pinText: TextView
    private lateinit var qrImage: ImageView
    private var qrPayload: String? = null
    private lateinit var toggleButton: Button
    private lateinit var serviceStatus: StatusRow
    private lateinit var screenShareStatus: StatusRow
    private lateinit var screenShareButton: Button
    private lateinit var accessibilityStatus: StatusRow
    private lateinit var mediaAccessStatus: StatusRow
    private lateinit var keyboardStatus: StatusRow
    private lateinit var devicesContainer: LinearLayout
    private lateinit var remoteContainer: LinearLayout
    private lateinit var subtitleText: TextView
    private lateinit var sections: List<Section>
    private lateinit var navItems: List<NavItem>
    private lateinit var gamepadStatus: StatusRow
    private lateinit var gamepadDevices: LinearLayout
    private lateinit var gamepadPageView: View
    private val gamepadListener = { refreshGamepad() }
    private lateinit var navigationView: View
    private lateinit var settingsPageView: View
    private lateinit var settingsButton: ImageView
    private var settingsOpen = false
    private var renderedSyncDevices: Any? = null
    private val syncListener = { runOnUiThread { showBackgroundOptions() } }
    private var currentSection = -1
    private var renderedPairedDevices: Any? = null
    private lateinit var headerView: View
    private lateinit var updateCard: View
    private lateinit var updateText: TextView
    private lateinit var updateButton: Button
    private var availableUpdate: AppRelease? = null
    private var lastUpdateCheck = 0L
    // Zurueck aus "Unbekannte Apps installieren": mit erteilter Freigabe gleich weiter, statt
    // dass man "Installieren" ein zweites Mal antippen muss.
    private var installAfterPermission = false

    // "Emphasized decelerate" aus Material 3: schneller Start, langes weiches Auslaufen.
    private val emphasized = PathInterpolator(0.05f, 0.7f, 0.1f, 1f)
    private val mediumFont = Typeface.create("sans-serif-medium", Typeface.NORMAL)

    private lateinit var remoteDevices: RemoteDevices
    private val remoteStatus = ConcurrentHashMap<String, String>()
    private var renderedRemoteDevices: Any? = null
    private var draggingRemote = false

    // Zugriff kann in den Systemeinstellungen kommen und gehen - refreshUi zeigt es dann neu an.
    private var showBackgroundOptions: () -> Unit = {}
    private val remoteCheckRunning = AtomicBoolean(false)
    private val remoteCheckExecutor = Executors.newSingleThreadExecutor()
    private lateinit var foundContainer: LinearLayout
    private lateinit var foundStatus: TextView
    private lateinit var usbStatus: StatusRow
    private lateinit var usbHint: TextView
    private lateinit var usbConnectButton: Button
    // Ergebnis der letzten USB-Pruefung auf 127.0.0.1:15050 (automatischer ADB-Tunnel vom PC).
    @Volatile
    private var usbHealth: JSONObject? = null
    private var renderedUsb: Any? = null
    // Ergebnis der letzten Netzwerksuche: Adresse und /health-Antwort (null, wenn sie fehlte).
    @Volatile
    private var foundDevices: List<Pair<String, JSONObject?>> = emptyList()
    private var renderedFound: Any? = null
    private var lastSearch = 0L
    private val searchRunning = AtomicBoolean(false)

    private val refreshHandler = Handler(Looper.getMainLooper())
    private val refreshRunnable = object : Runnable {
        override fun run() {
            refreshUi()
            refreshHandler.postDelayed(this, 2000)
        }
    }

    /** Punkt plus Text - die Farbe traegt den Zustand, damit er ohne Lesen erkennbar ist. */
    private inner class StatusRow(
        val row: LinearLayout,
        private val dot: View,
        private val label: TextView,
    ) {
        private var current = color(R.color.brand_text_muted)

        // refreshUi setzt alle 2 s denselben Zustand - animiert wird nur ein Wechsel.
        fun set(text: String, color: Int) {
            label.swapText(text)
            if (color == current) return
            ValueAnimator.ofArgb(current, color).apply {
                duration = 400
                addUpdateListener { (dot.background as GradientDrawable).setColor(it.animatedValue as Int) }
                start()
            }
            current = color
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        remoteDevices = RemoteDevices(this)
        requestNotificationPermissionIfNeeded()
        // Nach einem App-Update oder wenn Android den Dienst beendet hat.
        RingListenerService.refresh(this)
        // Randlos: der Farbschein oben laeuft unter die Statusleiste, Abstaende kommen aus den Insets.
        WindowCompat.setDecorFitsSystemWindows(window, false)
        window.statusBarColor = Color.TRANSPARENT
        window.navigationBarColor = Color.TRANSPARENT
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) window.isNavigationBarContrastEnforced = false
        setContentView(buildLayout())
        handleUpdateStatus(intent)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleUpdateStatus(intent)
        if (intent.getBooleanExtra(EXTRA_OPEN_SETTINGS, false)) {
            intent.removeExtra(EXTRA_OPEN_SETTINGS)
            showSettings(true)
        }
    }

    override fun onResume() {
        super.onResume()
        BluetoothGamepad.listeners += gamepadListener
        RingListenerService.listeners += syncListener
        refreshHandler.post(refreshRunnable)
        checkForUpdate()
        if (installAfterPermission) {
            installAfterPermission = false
            if (packageManager.canRequestPackageInstalls()) installUpdate()
        }
    }

    override fun onPause() {
        BluetoothGamepad.listeners -= gamepadListener
        RingListenerService.listeners -= syncListener
        refreshHandler.removeCallbacks(refreshRunnable)
        super.onPause()
    }

    @Suppress("DEPRECATION")
    override fun onBackPressed() {
        if (settingsOpen) {
            showSettings(false)
            return
        }
        super.onBackPressed()
    }

    override fun onDestroy() {
        remoteCheckExecutor.shutdownNow()
        super.onDestroy()
    }

    /** Ein Bereich der App mit eigenem Eintrag in der Leiste unten. */
    private class Section(val label: String, val subtitle: String, val icon: Int, val page: View)

    private fun buildLayout(): View {
        // Weitere Bereiche (z. B. ein Bluetooth-Controller) sind nur ein Eintrag mehr hier.
        sections = listOf(
            Section("Steuern", "Andere Geräte von hier steuern", R.drawable.ic_nav_control, controlPage()),
            Section("Freigeben", "Dieses Telefon fernsteuern lassen", R.drawable.ic_nav_share, sharePage()),
            Section("Controller", "Handy als Bluetooth-Controller", R.drawable.ic_nav_gamepad, gamepadPage()),
        )

        val root = column().apply { setPadding(dp(20), dp(16), dp(20), dp(32)) }
        root.addView(header())
        root.addView(updateCard())
        sections.forEach {
            root.addView(it.page)
            (it.page as ViewGroup).layoutTransition = smoothResize()
        }
        settingsPageView = settingsPage().apply {
            visibility = View.GONE
            (this as ViewGroup).layoutTransition = smoothResize()
        }
        root.addView(settingsPageView)

        val scroll = ScrollView(this).apply {
            isFillViewport = true
            addView(root)
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f)
        }
        val navigation = navigationBar()
        navigationView = navigation

        return column().apply {
            background = backgroundGlow()
            addView(scroll)
            addView(navigation)
            ViewCompat.setOnApplyWindowInsetsListener(this) { view, insets ->
                val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars())
                // One UI: die Leiste reicht bis unter die Navigationsleiste des Systems.
                view.setPadding(bars.left, bars.top, bars.right, if (oneUi) 0 else bars.bottom)
                if (oneUi) navigation.setPadding(0, 0, 0, bars.bottom)
                insets
            }
            showSection(prefs().getInt(KEY_SECTION, 0).coerceIn(sections.indices))
            if (intent.getBooleanExtra(EXTRA_OPEN_SETTINGS, false)) {
                intent.removeExtra(EXTRA_OPEN_SETTINGS)
                showSettings(true)
            }
        }
    }

    // Weicher Farbschein oben links (Cyan) und rechts (Blau) gibt der dunklen Flaeche Tiefe.
    private fun backgroundGlow(): Drawable {
        fun glow(colorId: Int, centerX: Float) = GradientDrawable().apply {
            gradientType = GradientDrawable.RADIAL_GRADIENT
            gradientRadius = dp(360).toFloat()
            setGradientCenter(centerX, 0f)
            colors = intArrayOf(withAlpha(color(colorId), 0x2E), Color.TRANSPARENT)
        }
        return LayerDrawable(
            arrayOf(
                ColorDrawable(color(R.color.brand_background)),
                glow(R.color.brand_accent, 0.1f),
                glow(R.color.brand_accent_deep, 0.95f),
            ),
        )
    }

    private inner class NavItem(private val pill: View, private val label: TextView, private val icon: ImageView) {
        private var tint = color(R.color.brand_text_muted)

        fun select(selected: Boolean) {
            val target = color(
                when {
                    !selected -> R.color.brand_text_muted
                    oneUi -> R.color.brand_text
                    else -> R.color.brand_accent
                },
            )
            if (target != tint) {
                ValueAnimator.ofArgb(tint, target).apply {
                    duration = 250
                    addUpdateListener {
                        label.setTextColor(it.animatedValue as Int)
                        icon.setColorFilter(it.animatedValue as Int)
                    }
                    start()
                }
                tint = target
            }
            label.setTypeface(null, if (selected) Typeface.BOLD else Typeface.NORMAL)
            // Die Pille waechst wie in Material 3 aus der Mitte auf.
            pill.animate()
                .alpha(if (selected) 1f else 0f)
                .scaleX(if (selected) 1f else 0.5f)
                .setDuration(if (selected) 400 else 200)
                .setInterpolator(emphasized)
                .start()
        }
    }

    // Die Leiste folgt dem System des Geraets: Samsung-Apps (One UI) haben unten eine Leiste ueber
    // die ganze Breite mit Trennlinie, aktiver Eintrag hell und fett; sonst Material 3 - schwebende
    // Leiste mit Pille hinter dem Symbol des aktiven Eintrags.
    private val oneUi = Build.MANUFACTURER.equals("samsung", ignoreCase = true)

    private fun navigationBar(): View {
        val bar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }

        navItems = sections.mapIndexed { index, section ->
            val pill = View(this).apply {
                background = GradientDrawable().apply {
                    cornerRadius = dp(16).toFloat()
                    // Akzent mit 20 % Deckkraft - wie der "secondary container" in Material 3.
                    setColor(withAlpha(color(R.color.brand_accent), 0x33))
                }
                alpha = 0f
                scaleX = 0.5f
                if (oneUi) visibility = View.GONE
            }
            val icon = ImageView(this).apply {
                setImageResource(section.icon)
                setColorFilter(color(R.color.brand_text_muted))
                layoutParams = FrameLayout.LayoutParams(dp(24), dp(24), Gravity.CENTER)
            }
            val label = TextView(this).apply {
                text = section.label
                gravity = Gravity.CENTER
                setTextColor(color(R.color.brand_text_muted))
                setTextSize(TypedValue.COMPLEX_UNIT_SP, if (oneUi) 13f else 12f)
                setPadding(0, dp(4), 0, 0)
            }
            bar.addView(
                column().apply {
                    gravity = Gravity.CENTER
                    addView(
                        FrameLayout(this@SetupActivity).apply {
                            addView(pill)
                            addView(icon)
                            layoutParams = LinearLayout.LayoutParams(dp(56), dp(32))
                        },
                    )
                    addView(label)
                    layoutParams = LinearLayout.LayoutParams(0, dp(64), 1f).apply {
                        leftMargin = dp(4)
                        rightMargin = dp(4)
                    }
                    setOnClickListener { showSection(index) }
                },
            )
            NavItem(pill, label, icon)
        }

        return if (oneUi) {
            column().apply {
                setBackgroundColor(color(R.color.brand_surface))
                addView(
                    View(this@SetupActivity).apply {
                        setBackgroundColor(color(R.color.brand_surface_stroke))
                        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1))
                    },
                )
                addView(bar.apply { setPadding(dp(12), dp(4), dp(12), dp(8)) })
            }
        } else {
            bar.apply {
                background = GradientDrawable().apply {
                    cornerRadius = dp(36).toFloat()
                    setColor(color(R.color.brand_surface))
                    setStroke(dp(1), color(R.color.brand_surface_stroke))
                }
                // Schatten, damit die Leiste ueber dem Inhalt schwebt.
                elevation = dp(8).toFloat()
                setPadding(dp(8), dp(4), dp(8), dp(4))
                layoutParams = LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.WRAP_CONTENT,
                ).apply { setMargins(dp(16), dp(4), dp(16), dp(12)) }
            }
        }
    }

    private fun showSection(index: Int) {
        val previous = currentSection
        if (index == previous) return
        currentSection = index
        sections.forEachIndexed { i, section ->
            section.page.visibility = if (i == index) View.VISIBLE else View.GONE
        }
        // Karten gleiten gestaffelt aus der Richtung des angetippten Eintrags herein, beim Start
        // zusammen mit dem Kopf von unten.
        val page = sections[index].page as ViewGroup
        val cards = (0 until page.childCount).map { page.getChildAt(it) }
        when {
            previous < 0 -> animateIn(listOf(headerView) + cards, 0, dp(24))
            index > previous -> animateIn(cards, dp(48), 0)
            else -> animateIn(cards, -dp(48), 0)
        }
        navItems.forEachIndexed { i, item -> item.select(i == index) }
        subtitleText.swapText(sections[index].subtitle)
        if (sections[index].page === gamepadPageView) refreshGamepad()
        prefs().edit().putInt(KEY_SECTION, index).apply()
    }

    private fun showSettings(open: Boolean) {
        if (open == settingsOpen) return
        settingsOpen = open
        if (open) {
            sections.forEach { it.page.visibility = View.GONE }
            settingsPageView.visibility = View.VISIBLE
            navigationView.visibility = View.GONE
            settingsButton.setImageResource(R.drawable.ic_nav_close)
            settingsButton.setColorFilter(color(R.color.brand_text))
            settingsButton.contentDescription = "Einstellungen schließen"
            subtitleText.swapText("Einstellungen")
            showBackgroundOptions()
            val page = settingsPageView as ViewGroup
            val cards = (0 until page.childCount).map { page.getChildAt(it) }.filter { it.visibility == View.VISIBLE }
            animateIn(cards, 0, dp(24))
        } else {
            settingsPageView.visibility = View.GONE
            navigationView.visibility = View.VISIBLE
            settingsButton.setImageResource(R.drawable.ic_nav_settings)
            settingsButton.setColorFilter(color(R.color.brand_text_muted))
            settingsButton.contentDescription = "Einstellungen"
            val index = currentSection.coerceIn(sections.indices)
            sections.forEachIndexed { i, section ->
                section.page.visibility = if (i == index) View.VISIBLE else View.GONE
            }
            subtitleText.swapText(sections[index].subtitle)
            val page = sections[index].page as ViewGroup
            val cards = (0 until page.childCount).map { page.getChildAt(it) }
            animateIn(cards, 0, dp(24))
            if (sections[index].page === gamepadPageView) refreshGamepad()
            refreshRemoteDevices()
        }
    }

    private fun animateIn(views: List<View>, fromX: Int, fromY: Int) {
        views.forEachIndexed { i, view ->
            view.alpha = 0f
            view.translationX = fromX.toFloat()
            view.translationY = fromY.toFloat()
            view.animate()
                .alpha(1f)
                .translationX(0f)
                .translationY(0f)
                .setStartDelay(i * 60L)
                .setDuration(450)
                .setInterpolator(emphasized)
                .start()
        }
    }

    // Neuer Text schiebt sich von unten herein, statt hart zu wechseln. Das Ziel steht im Tag,
    // damit ein Wechsel zurueck mitten in der Animation nicht bei Deckkraft 0 stehen bleibt.
    private fun TextView.swapText(value: String) {
        if ((tag ?: text.toString()) == value) return
        if (text.isEmpty()) {
            text = value
            return
        }
        tag = value
        animate().alpha(0f).translationY(-dp(6).toFloat()).setStartDelay(0).setDuration(120)
            .setInterpolator(emphasized)
            .withEndAction {
                text = value
                tag = null
                translationY = dp(6).toFloat()
                animate().alpha(1f).translationY(0f).setDuration(280).setInterpolator(emphasized).start()
            }
            .start()
    }

    // Antippen drueckt die Flaeche leicht ein, Loslassen federt zurueck. false: Klick und Ripple
    // laufen normal weiter.
    @SuppressLint("ClickableViewAccessibility")
    private fun <T : View> T.pressScale(scale: Float = 0.96f): T = apply {
        setOnTouchListener { view, event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN ->
                    view.animate().scaleX(scale).scaleY(scale).setStartDelay(0).setDuration(100)
                        .setInterpolator(emphasized).start()
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL ->
                    view.animate().scaleX(1f).scaleY(1f).setStartDelay(0).setDuration(350)
                        .setInterpolator(OvershootInterpolator(2.5f)).start()
            }
            false
        }
    }

    // Aendert sich eine Hoehe (Liste waechst, Zeile erscheint), gleiten die Inhalte statt zu
    // springen. Ein-/Ausblenden selbst bleibt sofort, sonst kaeme es animateIn in die Quere.
    private fun smoothResize() = LayoutTransition().apply {
        enableTransitionType(LayoutTransition.CHANGING)
        disableTransitionType(LayoutTransition.APPEARING)
        disableTransitionType(LayoutTransition.DISAPPEARING)
    }

    private fun prefs() = getSharedPreferences("setup", MODE_PRIVATE)

    private fun controlPage(): View = column().apply {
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

    private fun settingsPage(): View = column().apply {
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
                            "Handy-Benachrichtigungen, Akkustand und „Gerät klingeln lassen“. Eine dauerhafte " +
                            "Benachrichtigung zeigt jederzeit, welcher PC verbunden ist. Das Öffnen eines anderen " +
                            "PCs unter „Steuern“ ändert diese Auswahl nicht."
                        setPadding(0, 0, 0, dp(12))
                    },
                )
                addView(syncDevicesContainer)
                toggleSyncButton = secondaryButton("") {
                    RingListenerService.setEnabled(
                        this@SetupActivity,
                        !RingListenerService.isEnabled(this@SetupActivity),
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
                val enable = !RingListenerService.syncsClipboard(this@SetupActivity)
                RingListenerService.setSyncsClipboard(this@SetupActivity, enable)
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
                val enable = !RingListenerService.forwardsNotifications(this@SetupActivity)
                RingListenerService.setForwardsNotifications(this@SetupActivity, enable)
                if (enable && !NotificationManagerCompat.getEnabledListenerPackages(this@SetupActivity).contains(packageName)) {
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
            val on = RingListenerService.isEnabled(this@SetupActivity)
            val status = RingListenerService.currentStatus(this@SetupActivity)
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

            val forwards = RingListenerService.forwardsNotifications(this@SetupActivity)
            val listener = NotificationManagerCompat.getEnabledListenerPackages(this@SetupActivity).contains(packageName)
            when {
                !forwards -> notifications.set("Benachrichtigungen an PC: aus", color(R.color.brand_text_muted))
                listener -> notifications.set("Benachrichtigungen an PC: an", color(R.color.brand_ok))
                else -> notifications.set("Benachrichtigungen an PC: Zugriff fehlt", color(R.color.brand_warn))
            }
            notificationsButton.text = if (forwards) "Nicht mehr senden" else "Benachrichtigungen senden"

            val syncs = RingListenerService.syncsClipboard(this@SetupActivity)
            when {
                !syncs -> clipboard.set("Zwischenablage: aus", color(R.color.brand_text_muted))
                YFRemoteAccessibilityService.instance != null -> clipboard.set("Zwischenablage: an", color(R.color.brand_ok))
                else -> clipboard.set("Zwischenablage: nur PC → Handy", color(R.color.brand_warn))
            }
            clipboardButton.text = if (syncs) "Abgleich ausschalten" else "Zwischenablage abgleichen"

            val devices = remoteDevices.load()
            val selectedUrl = status.deviceUrl ?: RingListenerService.targetUrl(this@SetupActivity)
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

                val radio = FrameLayout(this@SetupActivity).apply {
                    background = GradientDrawable().apply {
                        shape = GradientDrawable.OVAL
                        setStroke(dp(2), if (selected) highlight else color(R.color.brand_text_muted))
                    }
                    layoutParams = LinearLayout.LayoutParams(dp(20), dp(20)).apply { rightMargin = dp(12) }
                    if (selected) {
                        addView(
                            View(this@SetupActivity).apply {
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
                    LinearLayout(this@SetupActivity).apply {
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
                            RingListenerService.setTargetUrl(this@SetupActivity, device.url)
                            if (!RingListenerService.isEnabled(this@SetupActivity)) {
                                RingListenerService.setEnabled(this@SetupActivity, true)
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
                                    TextView(this@SetupActivity).apply {
                                        text = device.name
                                        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
                                        setTextColor(color(R.color.brand_text))
                                        if (selected) setTypeface(null, Typeface.BOLD)
                                    },
                                )
                                if (subtext.isNotEmpty()) {
                                    addView(
                                        TextView(this@SetupActivity).apply {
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

    private fun sharePage(): View = column().apply {
        val root = this
        root.addView(
            card("Verbindung").apply {
                addressText = mutedText()
                addView(addressText)

                pinText = TextView(this@SetupActivity).apply {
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

                qrImage = ImageView(this@SetupActivity).apply {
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

    private fun header(): View = LinearLayout(this).also { headerView = it }.apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        setPadding(dp(4), dp(8), 0, dp(24))

        addView(
            ImageView(this@SetupActivity).apply {
                setImageResource(R.mipmap.ic_launcher)
                layoutParams = LinearLayout.LayoutParams(dp(52), dp(52))
            },
        )
        addView(
            column().apply {
                layoutParams = LinearLayout.LayoutParams(
                    0,
                    ViewGroup.LayoutParams.WRAP_CONTENT,
                    1f,
                ).apply {
                    leftMargin = dp(14)
                    rightMargin = dp(8)
                }

                addView(
                    TextView(this@SetupActivity).apply {
                        text = "YFRemote"
                        setTextSize(TypedValue.COMPLEX_UNIT_SP, 28f)
                        typeface = mediumFont
                        setTextColor(color(R.color.brand_text))
                    },
                )
                subtitleText = mutedText()
                addView(subtitleText)
            },
        )
        settingsButton = ImageView(this@SetupActivity).apply {
            setImageResource(R.drawable.ic_nav_settings)
            setColorFilter(color(R.color.brand_text_muted))
            contentDescription = "Einstellungen"
            scaleType = ImageView.ScaleType.CENTER_INSIDE
            setPadding(dp(10), dp(10), dp(10), dp(10))
            background = RippleDrawable(
                ColorStateList.valueOf(withAlpha(Color.WHITE, 0x26)),
                GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(color(R.color.brand_surface))
                    setStroke(dp(1), color(R.color.brand_surface_stroke))
                },
                GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(Color.WHITE)
                },
            )
            layoutParams = LinearLayout.LayoutParams(dp(44), dp(44))
            setOnClickListener { showSettings(!settingsOpen) }
            pressScale(0.92f)
        }
        addView(settingsButton)
    }

    private fun updateCard(): View = card("Update verfügbar").also { updateCard = it }.apply {
        visibility = View.GONE
        updateText = mutedText()
        addView(updateText)
        updateButton = primaryButton("Installieren") { installUpdate() }
        addView(updateButton)
    }

    // Wie der Tray unter Windows: beim Start und danach alle 6 Stunden, solange die App offen ist.
    private fun checkForUpdate() {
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

    private fun installUpdate() {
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
    private fun handleUpdateStatus(intent: Intent?) {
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

    private fun updateFailed(message: String) {
        if (availableUpdate == null) return
        updateText.text = message
        updateButton.isEnabled = true
        updateButton.text = "Erneut versuchen"
    }

    private fun card(title: String): LinearLayout = column().apply {
        background = GradientDrawable().apply {
            cornerRadius = dp(24).toFloat()
            setColor(color(R.color.brand_surface))
            setStroke(dp(1), color(R.color.brand_surface_stroke))
        }
        setPadding(dp(20), dp(18), dp(20), dp(20))
        layoutParams = LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT,
            ViewGroup.LayoutParams.WRAP_CONTENT,
        ).apply { bottomMargin = dp(16) }
        layoutTransition = smoothResize()

        addView(
            TextView(this@SetupActivity).apply {
                text = title
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 17f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text))
                setPadding(0, 0, 0, dp(12))
            },
        )
    }

    private fun statusRow(): StatusRow {
        val dot = View(this).apply {
            background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(color(R.color.brand_text_muted))
            }
            layoutParams = LinearLayout.LayoutParams(dp(10), dp(10)).apply { rightMargin = dp(10) }
        }
        val label = TextView(this).apply {
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
            setTextColor(color(R.color.brand_text))
        }
        val row = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, dp(2), 0, dp(10))
            addView(dot)
            addView(label)
        }

        return StatusRow(row, dot, label)
    }

    private fun primaryButton(text: String, onClick: () -> Unit): Button = styledButton(
        text,
        GradientDrawable(
            GradientDrawable.Orientation.LEFT_RIGHT,
            intArrayOf(color(R.color.brand_accent), color(R.color.brand_accent_deep)),
        ),
        color(R.color.brand_background),
        onClick,
    )

    private fun secondaryButton(text: String, onClick: () -> Unit): Button = styledButton(
        text,
        GradientDrawable().apply { setColor(color(R.color.brand_surface_high)) },
        color(R.color.brand_text),
        onClick,
    )

    private fun styledButton(
        text: String,
        fill: GradientDrawable,
        textColor: Int,
        onClick: () -> Unit,
    ): Button = Button(this).apply {
        this.text = text
        isAllCaps = false
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        typeface = mediumFont
        setTextColor(textColor)
        // Ripple statt Farbwechsel beim Druecken; die Pillenform des Hintergrunds begrenzt sie.
        background = RippleDrawable(
            ColorStateList.valueOf(withAlpha(Color.WHITE, 0x33)),
            fill.apply { cornerRadius = dp(24).toFloat() },
            null,
        )
        // Das Material-Theme hebt Buttons per Elevation-Animation an - zusammen mit einem
        // eigenen Hintergrund sieht das nach abgeschnittenem Schatten aus.
        stateListAnimator = null
        layoutParams = LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT,
            dp(48),
        ).apply { topMargin = dp(8) }
        setOnClickListener { onClick() }
        pressScale()
    }

    private fun mutedText(): TextView = TextView(this).apply {
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
        setTextColor(color(R.color.brand_text_muted))
    }

    private fun textInput(hint: String): EditText = EditText(this).apply {
        fun box(stroke: Int) = GradientDrawable().apply {
            cornerRadius = dp(16).toFloat()
            setColor(color(R.color.brand_background))
            setStroke(dp(if (stroke == color(R.color.brand_accent)) 2 else 1), stroke)
        }

        this.hint = hint
        setSingleLine()
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        setTextColor(color(R.color.brand_text))
        setHintTextColor(color(R.color.brand_text_muted))
        background = StateListDrawable().apply {
            addState(intArrayOf(android.R.attr.state_focused), box(color(R.color.brand_accent)))
            addState(intArrayOf(), box(color(R.color.brand_surface_stroke)))
            // Der Akzentrahmen blendet beim Fokus weich ein.
            setEnterFadeDuration(200)
            setExitFadeDuration(200)
        }
        setPadding(dp(14), 0, dp(14), 0)
        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(48)).apply {
            topMargin = dp(8)
        }
    }

    private fun column(): LinearLayout =
        LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

    // Eigener Dialog statt AlertDialog: der kommt im grauen System-Look und passt nicht zu den
    // Karten und Buttons der App.
    private fun showDialog(dialog: Dialog, content: View) {
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE)
        dialog.setContentView(content)
        dialog.window?.apply {
            // Der Abstand zum Bildschirmrand kommt aus dem Hintergrund, so wie beim System-Dialog.
            setBackgroundDrawable(InsetDrawable(ColorDrawable(Color.TRANSPARENT), dp(20)))
            setWindowAnimations(R.style.DialogAnimation)
            // Ab Android 12 verschwimmt die App dahinter, sofern das Geraet Unschaerfe unterstuetzt.
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                addFlags(WindowManager.LayoutParams.FLAG_BLUR_BEHIND)
                attributes = attributes.apply { blurBehindRadius = dp(24) }
            }
        }
        dialog.show()
        dialog.window?.setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
    }

    // Nur Apps, die schon benachrichtigt haben: alle installierten waeren eine lange Liste voller Apps,
    // die nie etwas melden.
    private fun showNotificationAppsDialog() {
        val dialog = Dialog(this)
        val apps = RingListenerService.notifyingApps(this)
            .map { app -> app to runCatching { packageManager.getApplicationLabel(packageManager.getApplicationInfo(app, 0)).toString() }.getOrDefault(app) }
            .sortedBy { it.second.lowercase() }
        val list = column()
        for ((app, label) in apps) {
            list.addView(
                CheckBox(this).apply {
                    text = label
                    isChecked = !RingListenerService.isAppMuted(this@SetupActivity, app)
                    setTextColor(color(R.color.brand_text))
                    buttonTintList = ColorStateList.valueOf(color(R.color.brand_accent))
                    setPadding(dp(6), dp(10), 0, dp(10))
                    setOnCheckedChangeListener { _, checked -> RingListenerService.setAppMuted(this@SetupActivity, app, !checked) }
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
                    ScrollView(this@SetupActivity).apply {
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

    private fun regeneratePin() {
        YFRemoteForegroundService.instance?.pairing?.regeneratePin()
        refreshUi()
    }

    private fun toggleService() {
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
    private fun toggleScreenShare() {
        val active = YFRemoteForegroundService.instance?.screenCapture?.isActive == true
        if (active) {
            startService(
                Intent(this, YFRemoteForegroundService::class.java)
                    .setAction(YFRemoteForegroundService.ACTION_DISABLE_SCREEN_CAPTURE),
            )
            refreshHandler.postDelayed({ refreshUi() }, 300)
        } else {
            val manager = getSystemService(MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            startActivityForResult(manager.createScreenCaptureIntent(), SCREEN_CAPTURE_REQUEST)
        }
    }

    private fun showPermissionsDialog(device: PairedDeviceInfo) {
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
                    ScrollView(this@SetupActivity).apply {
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
                            Toast.makeText(this@SetupActivity, "Rechte konnten nicht gespeichert werden.", Toast.LENGTH_LONG).show()
                        }
                        dialog.dismiss()
                        refreshUi()
                    },
                )
                addView(secondaryButton("Abbrechen") { dialog.dismiss() })
            },
        )
    }

    private fun showAddDeviceDialog() {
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
                    LinearLayout(this@SetupActivity).apply {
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
    private fun scanQrCode() {
        IntentIntegrator(this)
            .setDesiredBarcodeFormats(IntentIntegrator.QR_CODE)
            .setPrompt("QR-Code aus dem Tray-Menü des PCs oder aus \"Freigeben\" eines Handys scannen")
            .setBeepEnabled(false)
            .setOrientationLocked(false)
            .initiateScan()
    }

    @Deprecated("Activity ohne AndroidX - onActivityResult ist hier der einzige Weg.")
    @Suppress("DEPRECATION")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode == SCREEN_CAPTURE_REQUEST) {
            if (resultCode == RESULT_OK && data != null) {
                ContextCompat.startForegroundService(
                    this,
                    Intent(this, YFRemoteForegroundService::class.java)
                        .setAction(YFRemoteForegroundService.ACTION_ENABLE_SCREEN_CAPTURE)
                        .putExtra(YFRemoteForegroundService.EXTRA_RESULT_CODE, resultCode)
                        .putExtra(YFRemoteForegroundService.EXTRA_RESULT_DATA, data),
                )
                refreshHandler.postDelayed({ refreshUi() }, 300)
            }
            return
        }
        val result = IntentIntegrator.parseActivityResult(requestCode, resultCode, data)
            ?: return super.onActivityResult(requestCode, resultCode, data)
        // contents == null: Scan abgebrochen.
        val contents = result.contents ?: return
        val qr = RemoteDevices.parseQrCode(contents) ?: run {
            Toast.makeText(this, "Kein YFRemote-QR-Code", Toast.LENGTH_LONG).show()
            return
        }
        val caSha256 = qr.caSha256
        if (caSha256 == null) {
            addScannedRemote(qr, null)
            return
        }

        // HTTPS: erst die CA vom PC laden und gegen den Fingerabdruck pruefen (Netzwerk, nicht auf dem Main-Thread).
        remoteCheckExecutor.execute {
            val ca = PinnedCa.fetch(qr.url, caSha256, qr.httpPort)
            runOnUiThread {
                if (ca == null) {
                    Toast.makeText(this, "Zertifikat des PCs konnte nicht geprüft werden", Toast.LENGTH_LONG).show()
                } else {
                    addScannedRemote(qr, Base64.encodeToString(ca.encoded, Base64.NO_WRAP))
                }
            }
        }
    }

    // Bekanntes Geraet behaelt seinen Namen, nur die PIN (und bei HTTPS die CA) kommt neu dazu.
    private fun addScannedRemote(qr: QrCode, ca: String?) {
        val known = remoteDevices.load().firstOrNull { it.url == qr.url }
        val device = known?.copy(ca = ca ?: known.ca)
            ?: RemoteDevice(qr.url, qr.url.substringAfter("://"), ca = ca)
        remoteDevices.add(device)
        openRemote(device, qr.pin)
    }

    // Die PIN im Fragment traegt der Web-Client selbst ins Kopplungsformular ein, wie beim QR-Code
    // im Browser (getPairingPinFromHash) - das Fragment erreicht den Server nie.
    private fun openRemote(device: RemoteDevice, pin: String? = null) {
        startActivity(
            Intent(this, RemoteWebActivity::class.java)
                .putExtra(RemoteWebActivity.EXTRA_URL, if (pin == null) device.url else "${device.url}/#pin=$pin")
                .putExtra(RemoteWebActivity.EXTRA_NAME, device.name)
                .putExtra(RemoteWebActivity.EXTRA_CA, device.ca),
        )
    }

    private fun removeRemote(device: RemoteDevice) {
        remoteDevices.remove(device.url)
        remoteStatus.remove(device.url)
        // Loescht das Pairing-Token im WebView, damit ein erneutes Hinzufuegen wieder die PIN
        // verlangt. Am Zielgeraet bleibt die Kopplung stehen, bis sie dort entfernt wird.
        WebStorage.getInstance().deleteOrigin(device.url)
        refreshUi()
    }

    private fun openUsbRemote() {
        val name = usbHealth?.optString("name").orEmpty().trim().ifEmpty { "PC" }
        openRemote(RemoteDevice(RemoteDevices.USB_URL, "$name (USB)"))
    }

    private fun refreshUsbCard() {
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

    private fun checkRemoteDevices(devices: List<RemoteDevice>) {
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
    private fun fetchHealth(device: RemoteDevice, timeoutMs: Int = 1500): JSONObject? = try {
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

    private fun wakeRemote(device: RemoteDevice) {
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
    private fun searchNetwork() {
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

    private fun refreshFound() {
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
                                TextView(this@SetupActivity).apply {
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

    private fun refreshRemoteDevices() {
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
                                TextView(this@SetupActivity).apply {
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

    private fun dropOnRemote(view: View, event: DragEvent, target: RemoteDevice): Boolean {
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

    private fun moveRemote(device: RemoteDevice, target: RemoteDevice): Boolean {
        remoteDevices.move(device.url, target.url)
        refreshRemoteDevices()
        return true
    }

    private fun deviceTabs(secureSelected: Boolean): View = LinearLayout(this).apply {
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
    private fun showEditDeviceDialog(device: RemoteDevice) {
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
                    LinearLayout(this@SetupActivity).apply {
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

    private fun remoteStatusText(status: String?): String = when (status) {
        null -> "Prüfe..."
        OFFLINE -> "Offline"
        "windows" -> "Online, Windows-PC"
        "linux" -> "Online, Linux-PC"
        "android" -> "Online, Android-Gerät"
        else -> "Online"
    }

    private fun gamepadPage(): View = column().also { gamepadPageView = it }.apply {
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
                        startActivity(Intent(this@SetupActivity, GamepadActivity::class.java))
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
    private fun refreshGamepad() {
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
                                TextView(this@SetupActivity).apply {
                                    text = device.name ?: device.address
                                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
                                    setTextColor(color(R.color.brand_text))
                                    if (connected) setTypeface(null, Typeface.BOLD)
                                },
                            )
                            if (connected) {
                                addView(
                                    TextView(this@SetupActivity).apply {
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
    private fun bluetoothPermissions(): Array<String> =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            arrayOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_ADVERTISE)
        } else {
            emptyArray()
        }

    private fun hasBluetoothPermissions(): Boolean =
        bluetoothPermissions().all { checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }

    private fun requestBluetoothPermissions() = requestPermissions(bluetoothPermissions(), BLUETOOTH_REQUEST)

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == BLUETOOTH_REQUEST) refreshGamepad()
    }

    private fun makeDiscoverable() {
        if (!hasBluetoothPermissions()) return requestBluetoothPermissions()
        startActivity(
            Intent(BluetoothAdapter.ACTION_REQUEST_DISCOVERABLE)
                .putExtra(BluetoothAdapter.EXTRA_DISCOVERABLE_DURATION, 120),
        )
    }

    private fun refreshUi() {
        // Verzoegerte Aufrufe koennen nach dem Schliessen kommen, dann nimmt der Executor nichts mehr an.
        if (isDestroyed) return
        refreshRemoteDevices()
        showBackgroundOptions()
        // Nur solange der Bereich offen ist - sonst meldet sich das Handy ungefragt als Controller an.
        if (gamepadDevices.isShown) refreshGamepad()

        val running = YFRemoteForegroundService.isRunning
        val service = YFRemoteForegroundService.instance

        val addresses = networkAddresses()
        val address = addresses.firstOrNull()
        val pin = service?.pairing?.getCurrentPin()?.first
        // Weitere Netze (z. B. WLAN plus Hotspot): Geraete im anderen Netz brauchen deren Adresse,
        // der QR-Code bleibt bei der ersten.
        addressText.text = "${address ?: "Adresse unbekannt"}:${KtorServer.DEFAULT_PORT}" +
            addresses.drop(1).joinToString("") { "\nAuch erreichbar: $it:${KtorServer.DEFAULT_PORT}" }
        pinText.swapText(pin ?: "------")
        // Gleicher Aufbau wie PairingQrCodePayload.cs. Die PIN steht ohnehin gross daneben, daher
        // anders als im Tray ohne Schalter immer im Code.
        showQrCode(if (address != null && pin != null) "http://$address:${KtorServer.DEFAULT_PORT}/#pin=$pin" else null)
        toggleButton.text = if (running) "Dienst stoppen" else "Dienst starten"
        serviceStatus.set(
            if (running) "Dienst läuft" else "Dienst gestoppt",
            if (running) color(R.color.brand_ok) else color(R.color.brand_error),
        )

        val screenActive = running && service?.screenCapture?.isActive == true
        screenShareButton.text = if (screenActive) "Bildschirmfreigabe stoppen" else "Bildschirm freigeben"
        screenShareStatus.set(
            if (screenActive) "Bildschirmfreigabe aktiv" else "Bildschirmfreigabe aus",
            if (screenActive) color(R.color.brand_ok) else color(R.color.brand_warn),
        )

        val mediaAccess = NotificationManagerCompat.getEnabledListenerPackages(this).contains(packageName)
        mediaAccessStatus.set(
            if (mediaAccess) "Medieninfos aktiv" else "Medieninfos aus",
            if (mediaAccess) color(R.color.brand_ok) else color(R.color.brand_warn),
        )

        val accessibilityActive = YFRemoteAccessibilityService.instance != null
        accessibilityStatus.set(
            if (accessibilityActive) "Bedienungshilfe aktiv" else "Bedienungshilfe inaktiv",
            if (accessibilityActive) color(R.color.brand_ok) else color(R.color.brand_error),
        )

        when {
            YFRemoteInputMethodService.instance != null ->
                keyboardStatus.set("Tastatur aktiv", color(R.color.brand_ok))

            isYFRemoteImeSelected() ->
                keyboardStatus.set("Tastatur ausgewählt, startet beim Tippen", color(R.color.brand_ok))

            isYFRemoteImeEnabled() ->
                keyboardStatus.set("Tastatur aktiviert, nicht ausgewählt", color(R.color.brand_warn))

            else -> keyboardStatus.set("Tastatur inaktiv", color(R.color.brand_error))
        }

        val devices = service?.pairing?.getPairedDevices().orEmpty()
        // Wie bei refreshRemoteDevices nur bei einer Aenderung neu aufbauen, sonst ginge ein Tipp
        // waehrend des Neuaufbaus verloren. lastSeenUtc zeigt die Liste nicht, zaehlt also nicht.
        val rendered = devices.map { Triple(it.id, it.name, it.permissions) }
        if (rendered == renderedPairedDevices) return
        renderedPairedDevices = rendered
        devicesContainer.removeAllViews()

        if (devices.isEmpty()) {
            devicesContainer.addView(mutedText().apply { text = "Noch kein Gerät gekoppelt." })
            return
        }

        for (device in devices) {
            devicesContainer.addView(
                LinearLayout(this).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                    setPadding(0, dp(4), 0, dp(4))

                    addView(
                        column().apply {
                            addView(
                                TextView(this@SetupActivity).apply {
                                    text = device.name
                                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
                                    setTextColor(color(R.color.brand_text))
                                },
                            )
                            addView(mutedText().apply { text = DevicePermission.describe(device.permissions) })
                            layoutParams =
                                LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
                                    .apply { marginEnd = dp(8) }
                        },
                    )
                    addView(
                        secondaryButton("Rechte") { showPermissionsDialog(device) }.apply {
                            layoutParams = LinearLayout.LayoutParams(
                                ViewGroup.LayoutParams.WRAP_CONTENT,
                                dp(42),
                            ).apply { marginEnd = dp(8) }
                        },
                    )
                    addView(
                        secondaryButton("Entkoppeln") {
                            service?.removeDevice(device.id)
                            refreshUi()
                        }.apply {
                            layoutParams = LinearLayout.LayoutParams(
                                ViewGroup.LayoutParams.WRAP_CONTENT,
                                dp(42),
                            )
                        },
                    )
                },
            )
        }
    }

    // refreshUi laeuft alle 2 s - neu gezeichnet wird nur, wenn sich Adresse oder PIN geaendert haben.
    private fun showQrCode(payload: String?) {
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

    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        }
    }

    // Settings.Secure statt nur der IME-Singleton-Instanz: Android erzeugt die IME erst, wenn sie
    // als Tastatur ausgewaehlt ist und ein Textfeld den Fokus bekommt - vorher waere "inaktiv"
    // irrefuehrend, obwohl der Nutzer alles richtig gemacht hat. "Aktiviert" und "ausgewaehlt" sind
    // zwei getrennte Schritte, deshalb zwei Abfragen.
    private fun isYFRemoteImeSelected(): Boolean =
        Settings.Secure.getString(contentResolver, Settings.Secure.DEFAULT_INPUT_METHOD)
            ?.startsWith("$packageName/") == true

    // Nicht ueber Settings.Secure.ENABLED_INPUT_METHODS: der Key ist ab targetSdk 34 gesperrt und
    // wirft eine SecurityException. InputMethodManager liefert dieselbe Liste offiziell.
    private fun isYFRemoteImeEnabled(): Boolean =
        inputMethodManager().enabledInputMethodList.any { it.packageName == packageName }

    private fun inputMethodManager() = getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager

    private fun color(id: Int): Int = ContextCompat.getColor(this, id)

    private fun withAlpha(color: Int, alpha: Int): Int = (color and 0x00FFFFFF) or (alpha shl 24)

    private fun dp(value: Int): Int = (value * resources.displayMetrics.density).toInt()

    // Die Gateway-Praeferenz von NetworkAddressService.cs passt hier nicht: Beim Hotspot hat gerade
    // der Mobilfunk das Gateway, die Geraete kommen aber ueber das Hotspot-Netz. Deshalb zaehlt, ob
    // ein Interface aktives WLAN/Ethernet oder Mobilfunk ist (Details bei lanAddresses).
    @Suppress("DEPRECATION") // allNetworks: der Ersatz waere ein NetworkCallback fuer eine Momentaufnahme.
    private fun networkAddresses(): List<String> = try {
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

    companion object {
        const val EXTRA_OPEN_SETTINGS = "open_settings"
        private const val OFFLINE = "offline"
        private const val KEY_SECTION = "section"
        private const val KEY_DEVICE_TAB_SECURE = "deviceTabSecure"
        private const val ACTION_UPDATE_STATUS = "com.yfremote.android.UPDATE_STATUS"
        private const val UPDATE_CHECK_INTERVAL_MS = 6 * 60 * 60 * 1000L
        private const val BLUETOOTH_REQUEST = 2
        private const val SCREEN_CAPTURE_REQUEST = 3
        private const val QR_SIZE_DP = 220
        // Solange "Steuern" offen ist, sucht die App so oft neu - ein gerade gestarteter PC taucht
        // dann ohne Antippen auf.
        private const val SEARCH_INTERVAL_MS = 30_000L
    }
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
