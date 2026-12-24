package com.yfremote.android

import android.Manifest
import android.animation.LayoutTransition
import android.animation.ValueAnimator
import android.annotation.SuppressLint
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.LayerDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Base64
import android.util.TypedValue
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.animation.OvershootInterpolator
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import android.widget.Button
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
import com.google.zxing.integration.android.IntentIntegrator
import com.yfremote.android.accessibility.YFRemoteAccessibilityService
import com.yfremote.android.bluetooth.BluetoothGamepad
import com.yfremote.android.ime.YFRemoteInputMethodService
import com.yfremote.android.remote.PinnedCa
import com.yfremote.android.remote.RemoteDevices
import com.yfremote.android.remote.RingListenerService
import com.yfremote.android.server.DevicePermission
import com.yfremote.android.server.KtorServer
import com.yfremote.android.service.YFRemoteForegroundService
import com.yfremote.android.update.AppRelease
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import org.json.JSONObject

internal const val OFFLINE = "offline"
internal const val KEY_SECTION = "section"
internal const val KEY_DEVICE_TAB_SECURE = "deviceTabSecure"
internal const val ACTION_UPDATE_STATUS = "com.yfremote.android.UPDATE_STATUS"
internal const val UPDATE_CHECK_INTERVAL_MS = 6 * 60 * 60 * 1000L
internal const val BLUETOOTH_REQUEST = 2
internal const val SCREEN_CAPTURE_REQUEST = 3
internal const val QR_SIZE_DP = 220
// Solange "Steuern" offen ist, sucht die App so oft neu - ein gerade gestarteter PC taucht
// dann ohne Antippen auf.
internal const val SEARCH_INTERVAL_MS = 30_000L

// Android-Aequivalent zu TrayApplicationContext (Windows) - PIN-Anzeige, gekoppelte Geraete,
// Links zu den zwei manuell zu erteilenden Berechtigungen, Start/Stopp fuer den Dienst (siehe
// PLAN.md, Stufe 5). Bewusst ohne AndroidX-UI-Toolkit (RecyclerView, Compose, Material) -
// programmatisch gebaute Views mit den Farben aus res/values/colors.xml.
class SetupActivity : Activity() {


    internal lateinit var addressText: TextView
    internal lateinit var pinText: TextView
    internal lateinit var qrImage: ImageView
    internal var qrPayload: String? = null
    internal lateinit var toggleButton: Button
    internal lateinit var serviceStatus: StatusRow
    internal lateinit var screenShareStatus: StatusRow
    internal lateinit var screenShareButton: Button
    internal lateinit var accessibilityStatus: StatusRow
    internal lateinit var mediaAccessStatus: StatusRow
    internal lateinit var keyboardStatus: StatusRow
    internal lateinit var devicesContainer: LinearLayout
    internal lateinit var remoteContainer: LinearLayout
    internal lateinit var subtitleText: TextView
    internal lateinit var sections: List<Section>
    internal lateinit var navItems: List<NavItem>
    internal lateinit var gamepadStatus: StatusRow
    internal lateinit var gamepadDevices: LinearLayout
    internal lateinit var gamepadPageView: View
    internal val gamepadListener = { refreshGamepad() }
    internal lateinit var navigationView: View
    internal lateinit var settingsPageView: View
    internal lateinit var settingsButton: ImageView
    internal var settingsOpen = false
    internal var renderedSyncDevices: Any? = null
    internal val syncListener = { runOnUiThread { showBackgroundOptions() } }
    internal var currentSection = -1
    internal var renderedPairedDevices: Any? = null
    internal lateinit var headerView: View
    internal lateinit var updateCard: View
    internal lateinit var updateText: TextView
    internal lateinit var updateButton: Button
    internal var availableUpdate: AppRelease? = null
    internal var lastUpdateCheck = 0L
    // Zurueck aus "Unbekannte Apps installieren": mit erteilter Freigabe gleich weiter, statt
    // dass man "Installieren" ein zweites Mal antippen muss.
    internal var installAfterPermission = false

    // "Emphasized decelerate" aus Material 3: schneller Start, langes weiches Auslaufen.
    internal val emphasized = PathInterpolator(0.05f, 0.7f, 0.1f, 1f)
    internal val mediumFont = Typeface.create("sans-serif-medium", Typeface.NORMAL)

    internal lateinit var remoteDevices: RemoteDevices
    internal val remoteStatus = ConcurrentHashMap<String, String>()
    internal var renderedRemoteDevices: Any? = null
    internal var draggingRemote = false

    // Zugriff kann in den Systemeinstellungen kommen und gehen - refreshUi zeigt es dann neu an.
    internal var showBackgroundOptions: () -> Unit = {}
    internal val remoteCheckRunning = AtomicBoolean(false)
    internal val remoteCheckExecutor = Executors.newSingleThreadExecutor()
    internal lateinit var foundContainer: LinearLayout
    internal lateinit var foundStatus: TextView
    internal lateinit var usbStatus: StatusRow
    internal lateinit var usbHint: TextView
    internal lateinit var usbConnectButton: Button
    // Ergebnis der letzten USB-Pruefung auf 127.0.0.1:15050 (automatischer ADB-Tunnel vom PC).
    @Volatile
    internal var usbHealth: JSONObject? = null
    internal var renderedUsb: Any? = null
    // Ergebnis der letzten Netzwerksuche: Adresse und /health-Antwort (null, wenn sie fehlte).
    @Volatile
    internal var foundDevices: List<Pair<String, JSONObject?>> = emptyList()
    internal var renderedFound: Any? = null
    internal var lastSearch = 0L
    internal val searchRunning = AtomicBoolean(false)

    internal val refreshHandler = Handler(Looper.getMainLooper())
    internal val refreshRunnable = object : Runnable {
        override fun run() {
            refreshUi()
            refreshHandler.postDelayed(this, 2000)
        }
    }

    /** Punkt plus Text - die Farbe traegt den Zustand, damit er ohne Lesen erkennbar ist. */
    internal inner class StatusRow(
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
    internal class Section(val label: String, val subtitle: String, val icon: Int, val page: View)

    internal fun buildLayout(): View {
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
    internal fun backgroundGlow(): Drawable {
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

    internal inner class NavItem(private val pill: View, private val label: TextView, private val icon: ImageView) {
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
    internal val oneUi = Build.MANUFACTURER.equals("samsung", ignoreCase = true)

    internal fun navigationBar(): View {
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

    internal fun showSection(index: Int) {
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

    internal fun showSettings(open: Boolean) {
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

    internal fun animateIn(views: List<View>, fromX: Int, fromY: Int) {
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
    internal fun TextView.swapText(value: String) {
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
    internal fun <T : View> T.pressScale(scale: Float = 0.96f): T = apply {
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
    internal fun smoothResize() = LayoutTransition().apply {
        enableTransitionType(LayoutTransition.CHANGING)
        disableTransitionType(LayoutTransition.APPEARING)
        disableTransitionType(LayoutTransition.DISAPPEARING)
    }

    internal fun prefs() = getSharedPreferences("setup", MODE_PRIVATE)

    internal fun header(): View = LinearLayout(this).also { headerView = it }.apply {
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

    internal fun statusRow(): StatusRow {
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

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == BLUETOOTH_REQUEST) refreshGamepad()
    }

    internal fun refreshUi() {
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

    internal fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        }
    }

    companion object {
        const val EXTRA_OPEN_SETTINGS = "open_settings"
    }
}
