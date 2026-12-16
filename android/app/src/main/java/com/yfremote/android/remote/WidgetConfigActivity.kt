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
import android.view.ViewGroup.LayoutParams
import android.widget.Button
import android.widget.CheckBox
import android.widget.LinearLayout
import android.widget.RadioButton
import android.widget.RadioGroup
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import android.widget.Toast
import com.yfremote.android.R

// Konfiguriert Medien-, PC-Status- und Schnellaktionen-Widgets beim Ablegen oder ueber langes
// Druecken ("reconfigurable") im YFRemote-Design (SetupActivity-Sprache): Ziel-PC, Design/Theme,
// Hintergrund-Deckkraft, Anzeige-Optionen und beim Schnellaktionen-Widget die Buttons.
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
        val devices = RemoteDevices(this).load()
        val selectedUrl = config.deviceUrl(widgetId)
        val selectedActions = config.quickActions(widgetId).toSet()
        val appearance = config.appearance(widgetId)

        var selectedOpacity = WidgetAppearance.OPACITY_OPTIONS
            .minByOrNull { kotlin.math.abs(it - appearance.opacityPercent) } ?: 100

        val widgetTitle = when {
            isQuickActions -> getString(R.string.quick_actions_widget_label)
            isSystemStats -> getString(R.string.stats_widget_label)
            else -> "YFRemote Medien"
        }

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(color(R.color.brand_background))
            setPadding(dp(20), dp(20), dp(20), dp(24))
            fitsSystemWindows = true
        }

        // Kopfzeile im YFRemote-Stil
        root.addView(
            TextView(this).apply {
                text = getString(R.string.widget_config_title)
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 24f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text))
            },
        )
        root.addView(
            TextView(this).apply {
                text = widgetTitle
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
                setTextColor(color(R.color.brand_text_muted))
                setPadding(0, dp(2), 0, dp(20))
            },
        )

        // Karte 1: Zielgeraet
        val deviceCard = card(getString(R.string.widget_config_device_header))
        val deviceGroup = RadioGroup(this).apply { orientation = RadioGroup.VERTICAL }
        val autoId = 1000
        deviceGroup.addView(
            styledRadio(
                id = autoId,
                label = getString(R.string.widget_config_device_last),
                checked = selectedUrl == null,
            ),
        )
        devices.forEachIndexed { index, device ->
            deviceGroup.addView(
                styledRadio(
                    id = autoId + 1 + index,
                    label = "${device.name} (${device.address})",
                    checked = selectedUrl == device.url,
                ),
            )
        }
        deviceCard.addView(deviceGroup)
        if (devices.isEmpty()) {
            deviceCard.addView(
                TextView(this).apply {
                    text = getString(R.string.widget_config_no_devices)
                    setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                    setTextColor(color(R.color.brand_text_muted))
                    setPadding(0, dp(8), 0, 0)
                },
            )
        }
        root.addView(deviceCard)

        // Karte 2: Design & Deckkraft
        val designCard = card(getString(R.string.widget_config_theme_header))
        val themeGroup = RadioGroup(this).apply { orientation = RadioGroup.VERTICAL }
        val themeBaseId = 2000
        WidgetTheme.entries.forEachIndexed { index, theme ->
            themeGroup.addView(
                styledRadio(
                    id = themeBaseId + index,
                    label = getString(theme.labelRes),
                    checked = appearance.theme == theme,
                ),
            )
        }
        designCard.addView(themeGroup)

        designCard.addView(
            TextView(this).apply {
                text = getString(R.string.widget_config_opacity_header)
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text_muted))
                setPadding(0, dp(14), 0, dp(8))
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
        }
        WidgetAppearance.OPACITY_OPTIONS.forEachIndexed { index, pct ->
            val chip = TextView(this).apply {
                text = "$pct %"
                gravity = Gravity.CENTER
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
                typeface = mediumFont
                setPadding(dp(8), dp(10), dp(8), dp(10))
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
        refreshOpacityChips()
        designCard.addView(opacityRow)
        root.addView(designCard)

        // Karte 3: Anzeige-Optionen
        val optionsCard = card(getString(R.string.widget_config_options_header))
        val statusSwitch = styledSwitch(getString(R.string.widget_config_show_status), appearance.showStatus)
        optionsCard.addView(statusSwitch)
        val detailsLabel = when {
            isQuickActions -> getString(R.string.widget_config_show_labels)
            isSystemStats -> getString(R.string.widget_config_show_bars)
            else -> getString(R.string.widget_config_show_track)
        }
        val detailsSwitch = styledSwitch(detailsLabel, appearance.showDetails)
        optionsCard.addView(detailsSwitch)
        root.addView(optionsCard)

        // Karte 4 (nur Schnellaktionen): Buttons waehlen
        val actionBoxes = linkedMapOf<QuickAction, CheckBox>()
        if (isQuickActions) {
            val actionsCard = card(getString(R.string.widget_config_actions_header))
            QuickAction.entries.forEach { action ->
                val box = styledCheckBox(getString(action.labelRes), action in selectedActions)
                actionBoxes[action] = box
                actionsCard.addView(box)
            }
            root.addView(actionsCard)
        }

        // Speichern (Primaer-Button mit Verlauf) + Abbrechen
        root.addView(
            primaryButton(getString(R.string.widget_config_save)) {
                val chosenUrl = when (val checked = deviceGroup.checkedRadioButtonId) {
                    autoId, -1 -> null
                    else -> devices.getOrNull(checked - autoId - 1)?.url
                }
                val chosenTheme = WidgetTheme.entries.getOrNull(themeGroup.checkedRadioButtonId - themeBaseId)
                    ?: WidgetTheme.SYSTEM
                if (isQuickActions) {
                    val chosenActions = actionBoxes.filterValues { it.isChecked }.keys.toList()
                    if (chosenActions.isEmpty()) {
                        Toast.makeText(this, R.string.widget_config_select_one_action, Toast.LENGTH_SHORT).show()
                        return@primaryButton
                    }
                    config.setQuickActions(widgetId, chosenActions)
                }
                config.setDeviceUrl(widgetId, chosenUrl)
                config.setAppearance(
                    widgetId,
                    WidgetAppearance(
                        theme = chosenTheme,
                        opacityPercent = selectedOpacity,
                        showStatus = statusSwitch.isChecked,
                        showDetails = detailsSwitch.isChecked,
                    ),
                )

                val options = manager.getAppWidgetOptions(widgetId)
                val views = when {
                    isQuickActions -> QuickActionsWidget.views(this, widgetId, options)
                    isSystemStats -> SystemStatsWidget.views(this, widgetId, options)
                    else -> MediaWidget.views(this, widgetId, options)
                }
                manager.updateAppWidget(widgetId, views)

                // Direkt einmal verbinden, damit Status / Titel / PC-Werte sofort sichtbar werden.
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

        val scroll = ScrollView(this).apply {
            setBackgroundColor(color(R.color.brand_background))
            isFillViewport = true
            addView(root)
        }
        setContentView(scroll)
    }

    private fun card(title: String): LinearLayout = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        background = GradientDrawable().apply {
            cornerRadius = dp(24).toFloat()
            setColor(color(R.color.brand_surface))
            setStroke(dp(1), color(R.color.brand_surface_stroke))
        }
        setPadding(dp(20), dp(18), dp(20), dp(18))
        layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(16)
        }
        addView(
            TextView(this@WidgetConfigActivity).apply {
                text = title
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 17f)
                typeface = mediumFont
                setTextColor(color(R.color.brand_text))
                setPadding(0, 0, 0, dp(10))
            },
        )
    }

    private fun styledRadio(id: Int, label: String, checked: Boolean): RadioButton = RadioButton(this).apply {
        this.id = id
        text = label
        isChecked = checked
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        setTextColor(color(R.color.brand_text))
        buttonTintList = compoundTint()
        setPadding(dp(8), dp(9), dp(4), dp(9))
    }

    private fun styledCheckBox(label: String, checked: Boolean): CheckBox = CheckBox(this).apply {
        text = label
        isChecked = checked
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        setTextColor(color(R.color.brand_text))
        buttonTintList = compoundTint()
        setPadding(dp(8), dp(8), dp(4), dp(8))
    }

    private fun styledSwitch(label: String, checked: Boolean): Switch = Switch(this).apply {
        text = label
        isChecked = checked
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        setTextColor(color(R.color.brand_text))
        thumbTintList = compoundTint()
        trackTintList = ColorStateList(
            arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf()),
            intArrayOf(withAlpha(color(R.color.brand_accent), 0x66), color(R.color.brand_surface_high)),
        )
        setPadding(0, dp(8), 0, dp(8))
        layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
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
        layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(4)
        }
        setOnClickListener { onClick() }
    }

    private fun compoundTint(): ColorStateList = ColorStateList(
        arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf()),
        intArrayOf(color(R.color.brand_accent), color(R.color.brand_text_muted)),
    )

    private fun color(resId: Int): Int = getColor(resId)

    private fun withAlpha(color: Int, alpha: Int): Int = (color and 0x00FFFFFF) or (alpha shl 24)

    private fun dp(value: Int): Int =
        TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, value.toFloat(), resources.displayMetrics).toInt()
}
