package com.yfremote.android.remote

import android.app.Activity
import android.appwidget.AppWidgetManager
import android.content.Intent
import android.os.Bundle
import android.util.TypedValue
import android.view.ViewGroup.LayoutParams
import android.widget.Button
import android.widget.CheckBox
import android.widget.LinearLayout
import android.widget.RadioButton
import android.widget.RadioGroup
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import com.yfremote.android.R

// Konfiguriert Medien-, PC-Status- und Schnellaktionen-Widgets beim Ablegen oder ueber langes
// Druecken ("reconfigurable"): waehlt den Ziel-PC und beim Schnellaktionen-Widget die Buttons.
class WidgetConfigActivity : Activity() {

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

        title = getString(R.string.widget_config_title)

        val config = WidgetConfig(this)
        val devices = RemoteDevices(this).load()
        val selectedUrl = config.deviceUrl(widgetId)
        val selectedActions = config.quickActions(widgetId).toSet()

        val pad = dp(20)
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, pad, pad, pad)
        }

        root.addView(sectionHeader(getString(R.string.widget_config_device_header)))

        val deviceGroup = RadioGroup(this).apply {
            orientation = RadioGroup.VERTICAL
        }
        val autoId = 1000
        deviceGroup.addView(
            RadioButton(this).apply {
                id = autoId
                text = getString(R.string.widget_config_device_last)
                setPadding(dp(6), dp(10), dp(6), dp(10))
                isChecked = selectedUrl == null
            },
        )
        devices.forEachIndexed { index, device ->
            deviceGroup.addView(
                RadioButton(this).apply {
                    id = autoId + 1 + index
                    text = "${device.name} (${device.address})"
                    setPadding(dp(6), dp(10), dp(6), dp(10))
                    isChecked = selectedUrl == device.url
                },
            )
        }
        root.addView(deviceGroup)

        if (devices.isEmpty()) {
            root.addView(
                TextView(this).apply {
                    text = getString(R.string.widget_config_no_devices)
                    setTextColor(getColor(R.color.brand_text_muted))
                    setPadding(0, dp(8), 0, dp(8))
                },
            )
        }

        val actionBoxes = linkedMapOf<QuickAction, CheckBox>()
        if (isQuickActions) {
            root.addView(
                sectionHeader(getString(R.string.widget_config_actions_header)).apply {
                    setPadding(0, dp(20), 0, dp(8))
                },
            )
            QuickAction.entries.forEach { action ->
                val box = CheckBox(this).apply {
                    text = getString(action.labelRes)
                    isChecked = action in selectedActions
                    setPadding(dp(6), dp(8), dp(6), dp(8))
                }
                actionBoxes[action] = box
                root.addView(box)
            }
        }

        val saveButton = Button(this).apply {
            text = getString(R.string.widget_config_save)
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(24)
            }
            setOnClickListener {
                val chosenUrl = when (val checked = deviceGroup.checkedRadioButtonId) {
                    autoId, -1 -> null
                    else -> devices.getOrNull(checked - autoId - 1)?.url
                }
                if (isQuickActions) {
                    val chosenActions = actionBoxes.filterValues { it.isChecked }.keys.toList()
                    if (chosenActions.isEmpty()) {
                        Toast.makeText(this@WidgetConfigActivity, R.string.widget_config_select_one_action, Toast.LENGTH_SHORT).show()
                        return@setOnClickListener
                    }
                    config.setQuickActions(widgetId, chosenActions)
                }
                config.setDeviceUrl(widgetId, chosenUrl)

                val options = manager.getAppWidgetOptions(widgetId)
                val views = when {
                    isQuickActions -> QuickActionsWidget.views(this@WidgetConfigActivity, widgetId, options)
                    isSystemStats -> SystemStatsWidget.views(this@WidgetConfigActivity, widgetId, options)
                    else -> MediaWidget.views(this@WidgetConfigActivity, widgetId, options)
                }
                manager.updateAppWidget(widgetId, views)

                // Direkt einmal verbinden, damit Status / Titel / PC-Werte sofort sichtbar werden.
                runCatching {
                    startForegroundService(
                        Intent(this@WidgetConfigActivity, MediaWidgetService::class.java)
                            .putExtra(MediaWidgetService.EXTRA_REFRESH_WIDGET_ID, widgetId)
                            .putExtra(MediaWidgetService.EXTRA_INCLUDE_STATS, isSystemStats),
                    )
                }

                setResult(RESULT_OK, Intent().putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, widgetId))
                finish()
            }
        }
        root.addView(saveButton)

        setContentView(ScrollView(this).apply { addView(root) })
    }

    private fun sectionHeader(label: String): TextView = TextView(this).apply {
        text = label
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
        setTextColor(getColor(R.color.brand_accent))
        setPadding(0, 0, 0, dp(8))
    }

    private fun dp(value: Int): Int =
        TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, value.toFloat(), resources.displayMetrics).toInt()
}
