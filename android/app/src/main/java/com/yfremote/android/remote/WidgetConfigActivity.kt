package com.yfremote.android.remote

import android.app.Activity
import android.appwidget.AppWidgetManager
import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Bundle
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams
import android.widget.Button
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import android.widget.Toast
import com.yfremote.android.R

// Konfiguriert Medien-, PC-Status- und Schnellaktionen-Widgets beim Ablegen oder ueber langes
// Druecken ("reconfigurable") im YFRemote-Design: oben eine feste Live-Vorschau des echten
// Widgets (RemoteViews.apply), in der Mitte scrollbare Karten fuer Ziel-PC, Design, Deckkraft,
// Anzeige-Optionen und Aktionen, unten der feste Speichern-Button.
class WidgetConfigActivity : Activity() {

    private val mediumFont by lazy { Typeface.create("sans-serif-medium", Typeface.NORMAL) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setResult(RESULT_CANCELED)

        val widgetId = intent.getIntExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, AppWidgetManager.INVALID_APPWIDGET_ID)
        if (widgetId == AppWidgetManager.INVALID_APPWIDGET_ID) {
            finish()
            return
        }

        val manager = AppWidgetManager.getInstance(this)
        val providerClass = manager.getAppWidgetInfo(widgetId)?.provider?.className
        val isQuickActions = providerClass == QuickActionsWidget::class.java.name
        val isSystemStats = providerClass == SystemStatsWidget::class.java.name

        val config = WidgetConfig(this)
        val remoteDevices = RemoteDevices(this)
        val devices = remoteDevices.load()
        val initialAppearance = config.appearance(widgetId)

        var selectedUrl: String? = config.deviceUrl(widgetId)
        var selectedTheme: WidgetTheme = initialAppearance.theme
        var selectedOpacity: Int = WidgetAppearance.OPACITY_OPTIONS
            .minByOrNull { kotlin.math.abs(it - initialAppearance.opacityPercent) } ?: 100
        var showStatus: Boolean = initialAppearance.showStatus
        var showDetails: Boolean = initialAppearance.showDetails
        val selectedActions: MutableList<QuickAction> = config.quickActions(widgetId).toMutableList()

        val widgetBadgeText = when {
            isQuickActions -> getString(R.string.quick_actions_widget_label)
            isSystemStats -> getString(R.string.stats_widget_label)
            else -> "YFRemote Medien"
        }

        // Hauptlayout: oben fester Kopf + Live-Vorschau, Mitte ScrollView, unten Speichern-Leiste.
        val page = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(color(R.color.brand_background))
            fitsSystemWindows = true
        }

        // Kopfzeile + Live-Vorschau
        val topSection = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(20), dp(16), dp(20), dp(12))
        }

        val headerRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, dp(12))
        }
        headerRow.addView(
            TextView(this).apply {
                text = getString(R.string.widget_config_title)
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 21f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text))
                layoutParams = LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f)
            },
        )
        headerRow.addView(
            TextView(this).apply {
                text = widgetBadgeText.removePrefix("YFRemote ")
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_accent))
                setPadding(dp(12), dp(5), dp(12), dp(5))
                background = GradientDrawable().apply {
                    cornerRadius = dp(16).toFloat()
                    setColor(withAlpha(color(R.color.brand_accent), 0x22))
                    setStroke(dp(1), withAlpha(color(R.color.brand_accent), 0x55))
                }
            },
        )
        topSection.addView(headerRow)

        // Live-Vorschau-Buehne (simuliert Homescreen-Hintergrund, damit Deckkraft direkt sichtbar ist)
        val previewStage = FrameLayout(this).apply {
            background = GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                intArrayOf(0xFF132544.toInt(), 0xFF1B3358.toInt(), 0xFF0E1B33.toInt()),
            ).apply {
                cornerRadius = dp(24).toFloat()
                setStroke(dp(1), color(R.color.brand_surface_stroke))
            }
            setPadding(dp(16), dp(16), dp(16), dp(16))
        }
        val previewHost = FrameLayout(this).apply {
            layoutParams = FrameLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT, Gravity.CENTER)
        }
        previewStage.addView(previewHost)
        topSection.addView(previewStage)
        page.addView(topSection)

        fun currentAppearance() = WidgetAppearance(
            theme = selectedTheme,
            opacityPercent = selectedOpacity,
            showStatus = showStatus,
            showDetails = showDetails,
        )

        fun updatePreview() {
            val previewDevice = WidgetConfig.resolveDevice(devices, selectedUrl, remoteDevices.lastUrl)
            val app = currentAppearance()
            val previewHeightDp = when {
                isSystemStats -> if (showDetails) 152 else 98
                isQuickActions -> if (selectedActions.size > 4) 144 else 88
                else -> if (showDetails) 110 else 78
            }
            val previewOpts = Bundle().apply {
                putInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH, 280)
                putInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT, previewHeightDp)
            }
            val rv = when {
                isQuickActions -> QuickActionsWidget.views(
                    context = this,
                    widgetId = widgetId,
                    options = previewOpts,
                    overrideDevice = previewDevice,
                    overrideAppearance = app,
                    overrideActions = selectedActions.toList(),
                    previewMode = true,
                )
                isSystemStats -> SystemStatsWidget.views(
                    context = this,
                    widgetId = widgetId,
                    options = previewOpts,
                    overrideDevice = previewDevice,
                    overrideAppearance = app,
                    previewMode = true,
                )
                else -> MediaWidget.views(
                    context = this,
                    widgetId = widgetId,
                    options = previewOpts,
                    overrideDevice = previewDevice,
                    overrideAppearance = app,
                    previewMode = true,
                )
            }
            previewHost.removeAllViews()
            runCatching {
                val applied = rv.apply(this, previewHost)
                applied.isClickable = false
                applied.isFocusable = false
                previewHost.addView(applied, FrameLayout.LayoutParams(LayoutParams.MATCH_PARENT, dp(previewHeightDp)))
            }
        }

        // Scrollbarer Einstellungsbereich
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(20), dp(4), dp(20), dp(16))
        }

        // Karte 1: Design & Deckkraft
        val designCard = card(getString(R.string.widget_config_theme_header))
        val themeTiles = linkedMapOf<WidgetTheme, LinearLayout>()
        val themeChecks = linkedMapOf<WidgetTheme, TextView>()
        fun refreshThemeTiles() {
            themeTiles.forEach { (theme, tile) ->
                val active = theme == selectedTheme
                tile.background = selectableTileDrawable(active, radiusDp = 16)
                themeChecks[theme]?.visibility = if (active) View.VISIBLE else View.INVISIBLE
            }
            updatePreview()
        }

        val themes = WidgetTheme.entries
        for (rowStart in themes.indices step 2) {
            val row = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                    if (rowStart > 0) topMargin = dp(8)
                }
            }
            for (offset in 0..1) {
                val theme = themes.getOrNull(rowStart + offset) ?: continue
                val (swatchBg, swatchAccent) = themeSwatchColors(theme)
                val checkMark = TextView(this).apply {
                    text = "✓"
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                    typeface = mediumFont
                    setTextColor(color(R.color.brand_accent))
                }
                val tile = LinearLayout(this).apply {
                    orientation = LinearLayout.VERTICAL
                    setPadding(dp(12), dp(11), dp(12), dp(11))
                    layoutParams = LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f).apply {
                        if (offset > 0) leftMargin = dp(8)
                    }
                    val topRow = LinearLayout(this@WidgetConfigActivity).apply {
                        orientation = LinearLayout.HORIZONTAL
                        gravity = Gravity.CENTER_VERTICAL
                    }
                    topRow.addView(
                        View(this@WidgetConfigActivity).apply {
                            background = GradientDrawable().apply {
                                shape = GradientDrawable.OVAL
                                setColor(swatchBg)
                                setStroke(dp(2), swatchAccent)
                            }
                            layoutParams = LinearLayout.LayoutParams(dp(18), dp(18))
                        },
                    )
                    topRow.addView(View(this@WidgetConfigActivity).apply { layoutParams = LinearLayout.LayoutParams(0, 1, 1f) })
                    topRow.addView(checkMark)
                    addView(topRow)
                    addView(
                        TextView(this@WidgetConfigActivity).apply {
                            text = shortThemeLabel(theme)
                            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                            typeface = mediumFont
                            setTextColor(color(R.color.brand_text))
                            setPadding(0, dp(8), 0, 0)
                        },
                    )
                    addView(
                        TextView(this@WidgetConfigActivity).apply {
                            text = themeSubtitle(theme)
                            setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f)
                            setTextColor(color(R.color.brand_text_muted))
                        },
                    )
                    setOnClickListener {
                        selectedTheme = theme
                        refreshThemeTiles()
                    }
                }
                themeTiles[theme] = tile
                themeChecks[theme] = checkMark
                row.addView(tile)
            }
            designCard.addView(row)
        }

        designCard.addView(
            TextView(this).apply {
                text = getString(R.string.widget_config_opacity_header)
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text_muted))
                setPadding(0, dp(16), 0, dp(8))
            },
        )
        val opacityRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
        }
        val opacityButtons = linkedMapOf<Int, TextView>()
        fun refreshOpacityChips() {
            opacityButtons.forEach { (pct, chip) ->
                val active = pct == selectedOpacity
                chip.setTextColor(color(if (active) R.color.brand_background else R.color.brand_text))
                chip.background = GradientDrawable().apply {
                    cornerRadius = dp(18).toFloat()
                    if (active) {
                        setColor(color(R.color.brand_accent))
                    } else {
                        setColor(color(R.color.brand_surface_high))
                        setStroke(dp(1), color(R.color.brand_surface_stroke))
                    }
                }
            }
            updatePreview()
        }
        WidgetAppearance.OPACITY_OPTIONS.forEachIndexed { index, pct ->
            val chip = TextView(this).apply {
                text = "$pct %"
                gravity = Gravity.CENTER
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                typeface = mediumFont
                setPadding(dp(8), dp(9), dp(8), dp(9))
                layoutParams = LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f).apply {
                    if (index > 0) leftMargin = dp(8)
                }
                setOnClickListener {
                    selectedOpacity = pct
                    refreshOpacityChips()
                }
            }
            opacityButtons[pct] = chip
            opacityRow.addView(chip)
        }
        designCard.addView(opacityRow)
        content.addView(designCard)

        // Karte 2: Zielgeraet (kompakte Auswahlzeilen)
        val deviceCard = card(getString(R.string.widget_config_device_header))
        val deviceRows = linkedMapOf<String?, Pair<LinearLayout, TextView>>()
        fun refreshDeviceRows() {
            deviceRows.forEach { (url, pair) ->
                val active = url == selectedUrl
                pair.first.background = selectableTileDrawable(active, radiusDp = 14)
                pair.second.visibility = if (active) View.VISIBLE else View.INVISIBLE
            }
            updatePreview()
        }
        fun addDeviceRow(url: String?, primary: String, secondary: String?, topMarginDp: Int) {
            val check = TextView(this).apply {
                text = "✓"
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_accent))
            }
            val row = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                setPadding(dp(14), dp(11), dp(14), dp(11))
                layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                    if (topMarginDp > 0) topMargin = dp(topMarginDp)
                }
                val col = LinearLayout(this@WidgetConfigActivity).apply {
                    orientation = LinearLayout.VERTICAL
                    layoutParams = LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f)
                    addView(
                        TextView(this@WidgetConfigActivity).apply {
                            text = primary
                            setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
                            typeface = mediumFont
                            setTextColor(color(R.color.brand_text))
                        },
                    )
                    if (secondary != null) {
                        addView(
                            TextView(this@WidgetConfigActivity).apply {
                                text = secondary
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f)
                                setTextColor(color(R.color.brand_text_muted))
                            },
                        )
                    }
                }
                addView(col)
                addView(check)
                setOnClickListener {
                    selectedUrl = url
                    refreshDeviceRows()
                }
            }
            deviceRows[url] = row to check
            deviceCard.addView(row)
        }
        addDeviceRow(null, getString(R.string.widget_config_device_last), "Folgt dem zuletzt geöffneten PC", 0)
        devices.forEach { device ->
            addDeviceRow(device.url, device.name, device.address, 8)
        }
        if (devices.isEmpty()) {
            deviceCard.addView(
                TextView(this).apply {
                    text = getString(R.string.widget_config_no_devices)
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                    setTextColor(color(R.color.brand_text_muted))
                    setPadding(0, dp(10), 0, 0)
                },
            )
        }
        content.addView(deviceCard)

        // Karte 3: Anzeige-Optionen
        val optionsCard = card(getString(R.string.widget_config_options_header))
        optionsCard.addView(
            styledSwitch(getString(R.string.widget_config_show_status), showStatus) { checked ->
                showStatus = checked
                updatePreview()
            },
        )
        optionsCard.addView(
            View(this).apply {
                setBackgroundColor(color(R.color.brand_surface_stroke))
                layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, dp(1)).apply {
                    topMargin = dp(6)
                    bottomMargin = dp(6)
                }
            },
        )
        val detailsLabel = when {
            isQuickActions -> getString(R.string.widget_config_show_labels)
            isSystemStats -> getString(R.string.widget_config_show_bars)
            else -> getString(R.string.widget_config_show_track)
        }
        optionsCard.addView(
            styledSwitch(detailsLabel, showDetails) { checked ->
                showDetails = checked
                updatePreview()
            },
        )
        content.addView(optionsCard)

        // Karte 4 (nur Schnellaktionen): 2-spaltige Icon-Kacheln
        if (isQuickActions) {
            val actionsCard = card(getString(R.string.widget_config_actions_header))
            val actionTiles = linkedMapOf<QuickAction, LinearLayout>()
            fun refreshActionTiles() {
                actionTiles.forEach { (action, tile) ->
                    tile.background = selectableTileDrawable(action in selectedActions, radiusDp = 14)
                }
                updatePreview()
            }
            val allActions = QuickAction.entries
            for (rowStart in allActions.indices step 2) {
                val row = LinearLayout(this).apply {
                    orientation = LinearLayout.HORIZONTAL
                    layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                        if (rowStart > 0) topMargin = dp(8)
                    }
                }
                for (offset in 0..1) {
                    val action = allActions.getOrNull(rowStart + offset) ?: continue
                    val tile = LinearLayout(this).apply {
                        orientation = LinearLayout.HORIZONTAL
                        gravity = Gravity.CENTER_VERTICAL
                        setPadding(dp(12), dp(11), dp(12), dp(11))
                        layoutParams = LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f).apply {
                            if (offset > 0) leftMargin = dp(8)
                        }
                        addView(
                            ImageView(this@WidgetConfigActivity).apply {
                                setImageResource(action.iconRes)
                                if (action.tintedByTheme) setColorFilter(color(R.color.brand_text))
                                layoutParams = LinearLayout.LayoutParams(dp(18), dp(18)).apply { rightMargin = dp(8) }
                            },
                        )
                        addView(
                            TextView(this@WidgetConfigActivity).apply {
                                text = getString(action.labelRes)
                                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                                typeface = mediumFont
                                setTextColor(color(R.color.brand_text))
                            },
                        )
                        setOnClickListener {
                            if (action in selectedActions) {
                                if (selectedActions.size <= 1) {
                                    Toast.makeText(this@WidgetConfigActivity, R.string.widget_config_select_one_action, Toast.LENGTH_SHORT).show()
                                    return@setOnClickListener
                                }
                                selectedActions.remove(action)
                            } else {
                                selectedActions.add(action)
                            }
                            refreshActionTiles()
                        }
                    }
                    actionTiles[action] = tile
                    row.addView(tile)
                }
                actionsCard.addView(row)
            }
            content.addView(actionsCard)
            refreshActionTiles()
        }

        val scroll = ScrollView(this).apply {
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, 0, 1f)
            isFillViewport = true
            addView(content)
        }
        page.addView(scroll)

        // Feste untere Aktionsleiste mit Speichern-Button
        val bottomBar = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(color(R.color.brand_background))
            setPadding(dp(20), dp(10), dp(20), dp(18))
        }
        bottomBar.addView(
            primaryButton(getString(R.string.widget_config_save)) {
                if (isQuickActions) {
                    if (selectedActions.isEmpty()) {
                        Toast.makeText(this, R.string.widget_config_select_one_action, Toast.LENGTH_SHORT).show()
                        return@primaryButton
                    }
                    config.setQuickActions(widgetId, selectedActions)
                }
                config.setDeviceUrl(widgetId, selectedUrl)
                config.setAppearance(widgetId, currentAppearance())

                val options = manager.getAppWidgetOptions(widgetId)
                val views = when {
                    isQuickActions -> QuickActionsWidget.views(this, widgetId, options)
                    isSystemStats -> SystemStatsWidget.views(this, widgetId, options)
                    else -> MediaWidget.views(this, widgetId, options)
                }
                manager.updateAppWidget(widgetId, views)

                runCatching {
                    startForegroundService(
                        Intent(this, MediaWidgetService::class.java)
                            .putExtra(MediaWidgetService.EXTRA_REFRESH_WIDGET_ID, widgetId)
                            .putExtra(MediaWidgetService.EXTRA_INCLUDE_STATS, isSystemStats),
                    )
                }

                setResult(RESULT_OK, Intent().putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, widgetId))
                finish()
            },
        )
        page.addView(bottomBar)

        setContentView(page)
        refreshThemeTiles()
        refreshOpacityChips()
        refreshDeviceRows()
    }

    private fun shortThemeLabel(theme: WidgetTheme): String = when (theme) {
        WidgetTheme.SYSTEM -> "Material You"
        WidgetTheme.DARK -> "YFRemote Dunkel"
        WidgetTheme.LIGHT -> "YFRemote Hell"
        WidgetTheme.AMOLED -> "Tiefschwarz"
    }

    private fun themeSubtitle(theme: WidgetTheme): String = when (theme) {
        WidgetTheme.SYSTEM -> "Wie Google & Samsung"
        WidgetTheme.DARK -> "Klassisch dunkel"
        WidgetTheme.LIGHT -> "Klassisch hell"
        WidgetTheme.AMOLED -> "Reines OLED-Schwarz"
    }

    private fun themeSwatchColors(theme: WidgetTheme): Pair<Int, Int> = when (theme) {
        WidgetTheme.SYSTEM -> 0xFF2C3238.toInt() to 0xFF7FD0FF.toInt()
        WidgetTheme.DARK -> 0xFF0B1220.toInt() to 0xFF38BDF8.toInt()
        WidgetTheme.LIGHT -> 0xFFF8FAFC.toInt() to 0xFF0284C7.toInt()
        WidgetTheme.AMOLED -> 0xFF000000.toInt() to 0xFF38BDF8.toInt()
    }

    private fun selectableTileDrawable(selected: Boolean, radiusDp: Int): GradientDrawable =
        GradientDrawable().apply {
            cornerRadius = dp(radiusDp).toFloat()
            if (selected) {
                setColor(withAlpha(color(R.color.brand_accent), 0x1F))
                setStroke(dp(1) + 1, color(R.color.brand_accent))
            } else {
                setColor(color(R.color.brand_surface_high))
                setStroke(dp(1), color(R.color.brand_surface_stroke))
            }
        }

    private fun card(title: String): LinearLayout = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        background = GradientDrawable().apply {
            cornerRadius = dp(24).toFloat()
            setColor(color(R.color.brand_surface))
            setStroke(dp(1), color(R.color.brand_surface_stroke))
        }
        setPadding(dp(18), dp(16), dp(18), dp(18))
        layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(14)
        }
        addView(
            TextView(this@WidgetConfigActivity).apply {
                text = title
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text))
                setPadding(0, 0, 0, dp(10))
            },
        )
    }

    private fun styledSwitch(label: String, checked: Boolean, onChanged: (Boolean) -> Unit): Switch = Switch(this).apply {
        text = label
        isChecked = checked
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
        setTextColor(color(R.color.brand_text))
        thumbTintList = ColorStateList(
            arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf()),
            intArrayOf(color(R.color.brand_accent), color(R.color.brand_text_muted)),
        )
        trackTintList = ColorStateList(
            arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf()),
            intArrayOf(withAlpha(color(R.color.brand_accent), 0x66), color(R.color.brand_surface_high)),
        )
        setPadding(0, dp(6), 0, dp(6))
        layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
        setOnCheckedChangeListener { _, isChecked -> onChanged(isChecked) }
    }

    private fun primaryButton(label: String, onClick: () -> Unit): Button = Button(this).apply {
        text = label
        isAllCaps = false
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        typeface = mediumFont
        setTextColor(color(R.color.brand_background))
        val fill = GradientDrawable(
            GradientDrawable.Orientation.LEFT_RIGHT,
            intArrayOf(color(R.color.brand_accent), color(R.color.brand_accent_deep)),
        ).apply { cornerRadius = dp(24).toFloat() }
        background = RippleDrawable(ColorStateList.valueOf(withAlpha(Color.WHITE, 0x33)), fill, null)
        stateListAnimator = null
        elevation = 0f
        setPadding(dp(20), dp(14), dp(20), dp(14))
        layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
        setOnClickListener { onClick() }
    }

    private fun color(resId: Int): Int = getColor(resId)

    private fun withAlpha(color: Int, alpha: Int): Int = (color and 0x00FFFFFF) or (alpha shl 24)

    private fun dp(value: Int): Int =
        TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, value.toFloat(), resources.displayMetrics).toInt()
}
