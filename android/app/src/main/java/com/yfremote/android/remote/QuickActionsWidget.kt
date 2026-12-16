package com.yfremote.android.remote

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.RemoteViews
import com.yfremote.android.R
import com.yfremote.android.SetupActivity

// Schnellaktionen-Widget: frei waehlbare Power-Aktionen (Sperren, Standby, Monitor aus,
// Herunterfahren, Neustart, Aufwecken) fuer einen konfigurierten PC, inkl. Verbindungsstatus.
class QuickActionsWidget : AppWidgetProvider() {

    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
        ids.forEach { id ->
            manager.updateAppWidget(id, views(context, id, manager.getAppWidgetOptions(id)))
        }
    }

    override fun onAppWidgetOptionsChanged(
        context: Context,
        manager: AppWidgetManager,
        widgetId: Int,
        newOptions: Bundle,
    ) {
        manager.updateAppWidget(widgetId, views(context, widgetId, newOptions))
    }

    override fun onDeleted(context: Context, ids: IntArray) {
        val config = WidgetConfig(context)
        ids.forEach { config.remove(it) }
    }

    internal companion object {
        private const val TWO_ROW_HEIGHT_DP = 110
        private const val HIDE_LABELS_WIDTH_DP = 190

        private data class Slot(val containerId: Int, val iconId: Int, val labelId: Int)

        private val ROW1_SLOTS = listOf(
            Slot(R.id.widget_action_0, R.id.widget_action_icon_0, R.id.widget_action_label_0),
            Slot(R.id.widget_action_1, R.id.widget_action_icon_1, R.id.widget_action_label_1),
            Slot(R.id.widget_action_2, R.id.widget_action_icon_2, R.id.widget_action_label_2),
            Slot(R.id.widget_action_3, R.id.widget_action_icon_3, R.id.widget_action_label_3),
        )
        private val ROW2_SLOTS = listOf(
            Slot(R.id.widget_action_4, R.id.widget_action_icon_4, R.id.widget_action_label_4),
            Slot(R.id.widget_action_5, R.id.widget_action_icon_5, R.id.widget_action_label_5),
            Slot(R.id.widget_action_6, R.id.widget_action_icon_6, R.id.widget_action_label_6),
        )

        fun refresh(context: Context) {
            val manager = AppWidgetManager.getInstance(context)
            val ids = manager.getAppWidgetIds(ComponentName(context, QuickActionsWidget::class.java))
            ids.forEach { id ->
                manager.updateAppWidget(id, views(context, id, manager.getAppWidgetOptions(id)))
            }
        }

        fun views(
            context: Context,
            widgetId: Int,
            options: Bundle? = null,
            overrideDevice: RemoteDevice? = null,
            overrideAppearance: WidgetAppearance? = null,
            overrideActions: List<QuickAction>? = null,
            previewMode: Boolean = false,
        ): RemoteViews {
            val views = RemoteViews(context.packageName, R.layout.widget_quick_actions)
            val config = WidgetConfig(context)
            val device = if (previewMode) overrideDevice else config.resolveDevice(widgetId)
            val actions = overrideActions ?: config.quickActions(widgetId)
            val appearance = overrideAppearance ?: config.appearance(widgetId)
            val stateStore = WidgetStateStore(context)
            val status = when {
                device != null -> stateStore.effectiveStatus(device.url).let {
                    if (previewMode && it == WidgetStateStore.ConnectionStatus.UNKNOWN) WidgetStateStore.ConnectionStatus.CONNECTED else it
                }
                previewMode -> WidgetStateStore.ConnectionStatus.CONNECTED
                else -> WidgetStateStore.ConnectionStatus.UNKNOWN
            }

            val minWidth = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH, 250) ?: 250
            val minHeight = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT, 70) ?: 70
            val hideLabels = !appearance.showDetails || (minWidth in 1 until HIDE_LABELS_WIDTH_DP)
            val twoRows = (minHeight >= TWO_ROW_HEIGHT_DP && actions.size >= 4) || actions.size > 4

            appearance.applyBackground(views)
            appearance.applyTextColors(
                views,
                primaryIds = intArrayOf(R.id.widget_name),
                mutedIds = intArrayOf(R.id.widget_status_text),
            )

            views.setTextViewText(
                R.id.widget_name,
                device?.name ?: if (previewMode) "Mein PC" else context.getString(R.string.widget_no_device),
            )
            views.setImageViewResource(R.id.widget_status_dot, WidgetStateStore.statusDotRes(status))
            views.setTextViewText(R.id.widget_status_text, context.getString(WidgetStateStore.statusLabelRes(status)))
            views.setViewVisibility(R.id.widget_status_area, if (appearance.showStatus) View.VISIBLE else View.GONE)
            views.setViewVisibility(R.id.widget_status_text, if (minWidth in 1 until HIDE_LABELS_WIDTH_DP) View.GONE else View.VISIBLE)

            if (!previewMode) {
                val open = if (device == null) {
                    Intent(context, SetupActivity::class.java)
                } else {
                    Intent(context, RemoteWebActivity::class.java)
                        .putExtra(RemoteWebActivity.EXTRA_URL, device.url)
                        .putExtra(RemoteWebActivity.EXTRA_NAME, device.name)
                        .putExtra(RemoteWebActivity.EXTRA_CA, device.ca)
                }
                views.setOnClickPendingIntent(
                    R.id.widget_name,
                    PendingIntent.getActivity(
                        context,
                        300_000 + widgetId * 20,
                        open.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                    ),
                )

                val refreshIntent = Intent(context, MediaWidgetService::class.java)
                    .putExtra(MediaWidgetService.EXTRA_REFRESH_WIDGET_ID, widgetId)
                    .putExtra(MediaWidgetService.EXTRA_INCLUDE_STATS, false)
                views.setOnClickPendingIntent(
                    R.id.widget_status_area,
                    PendingIntent.getForegroundService(
                        context,
                        300_000 + widgetId * 20 + 1,
                        refreshIntent,
                        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                    ),
                )
            }

            val (row1Actions, row2Actions) = if (twoRows) {
                val split = (actions.size + 1) / 2
                actions.take(split) to actions.drop(split).take(ROW2_SLOTS.size)
            } else {
                actions.take(ROW1_SLOTS.size) to emptyList()
            }

            bindRow(context, views, widgetId, appearance, ROW1_SLOTS, row1Actions, hideLabels, previewMode, requestBase = 300_000 + widgetId * 20 + 2)
            views.setViewVisibility(R.id.widget_actions_row_2, if (row2Actions.isEmpty()) View.GONE else View.VISIBLE)
            bindRow(context, views, widgetId, appearance, ROW2_SLOTS, row2Actions, hideLabels, previewMode, requestBase = 300_000 + widgetId * 20 + 10)
            return views
        }

        private fun bindRow(
            context: Context,
            views: RemoteViews,
            widgetId: Int,
            appearance: WidgetAppearance,
            slots: List<Slot>,
            actions: List<QuickAction>,
            hideLabels: Boolean,
            previewMode: Boolean,
            requestBase: Int,
        ) {
            slots.forEachIndexed { index, slot ->
                val action = actions.getOrNull(index)
                if (action == null) {
                    views.setViewVisibility(slot.containerId, View.GONE)
                } else {
                    views.setViewVisibility(slot.containerId, View.VISIBLE)
                    views.setInt(slot.containerId, "setBackgroundResource", appearance.theme.tileDrawableRes)
                    views.setImageViewResource(slot.iconId, action.iconRes)
                    if (action.tintedByTheme) {
                        appearance.applyIconTint(views, intArrayOf(slot.iconId))
                    }
                    appearance.applyTextColors(views, primaryIds = intArrayOf(slot.labelId))
                    views.setTextViewText(slot.labelId, context.getString(action.labelRes))
                    views.setContentDescription(slot.containerId, context.getString(action.labelRes))
                    views.setViewVisibility(slot.labelId, if (hideLabels) View.GONE else View.VISIBLE)
                    if (!previewMode) {
                        val intent = Intent(context, MediaWidgetService::class.java)
                            .putExtra(MediaWidgetService.EXTRA_QUICK_ACTION, action.id)
                            .putExtra(MediaWidgetService.EXTRA_WIDGET_ID, widgetId)
                        views.setOnClickPendingIntent(
                            slot.containerId,
                            PendingIntent.getForegroundService(
                                context,
                                requestBase + index,
                                intent,
                                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                            ),
                        )
                    }
                }
            }
        }
    }
}
