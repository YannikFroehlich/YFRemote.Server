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

// PC-Status-Widget: zeigt CPU-, GPU- und RAM-Auslastung samt Temperaturen sowie den Verbindungsstatus
// des gewaehlten PCs. Tippen auf den Status oder das Aktualisieren-Symbol prueft sofort neu.
class SystemStatsWidget : AppWidgetProvider() {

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
        private const val COMPACT_HEIGHT_DP = 110
        private const val COMPACT_WIDTH_DP = 210

        fun refresh(context: Context) {
            val manager = AppWidgetManager.getInstance(context)
            val ids = manager.getAppWidgetIds(ComponentName(context, SystemStatsWidget::class.java))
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
            previewMode: Boolean = false,
        ): RemoteViews {
            val views = RemoteViews(context.packageName, R.layout.widget_system_stats)
            val config = WidgetConfig(context)
            val device = if (previewMode) overrideDevice else config.resolveDevice(widgetId)
            val appearance = overrideAppearance ?: config.appearance(widgetId)
            val stateStore = WidgetStateStore(context)
            val stats = device?.let { stateStore.get(it.url).stats } ?: if (previewMode) {
                WidgetStateStore.StatsSnapshot(38, 56, 24, 48, 14_540, 32_768, 0L)
            } else {
                null
            }
            val status = when {
                device != null -> stateStore.effectiveStatus(device.url).let {
                    if (previewMode && it == WidgetStateStore.ConnectionStatus.UNKNOWN) WidgetStateStore.ConnectionStatus.CONNECTED else it
                }
                previewMode -> WidgetStateStore.ConnectionStatus.CONNECTED
                else -> WidgetStateStore.ConnectionStatus.UNKNOWN
            }

            val minWidth = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH, 250) ?: 250
            val minHeight = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT, 130) ?: 130
            val compactHeight = minHeight in 1 until COMPACT_HEIGHT_DP
            val compactWidth = minWidth in 1 until COMPACT_WIDTH_DP

            appearance.applyBackground(views)
            appearance.applyTextColors(
                views,
                primaryIds = intArrayOf(R.id.widget_name, R.id.widget_cpu_value, R.id.widget_gpu_value, R.id.widget_ram_value),
                mutedIds = intArrayOf(R.id.widget_status_text, R.id.widget_cpu_label, R.id.widget_gpu_label, R.id.widget_ram_label),
            )
            appearance.applyMutedIconTint(views, intArrayOf(R.id.widget_refresh))

            views.setTextViewText(
                R.id.widget_name,
                device?.name ?: if (previewMode) "Mein PC" else context.getString(R.string.widget_no_device),
            )
            views.setImageViewResource(R.id.widget_status_dot, WidgetStateStore.statusDotRes(status))
            views.setTextViewText(R.id.widget_status_text, context.getString(WidgetStateStore.statusLabelRes(status)))
            views.setViewVisibility(R.id.widget_status_dot, if (appearance.showStatus) View.VISIBLE else View.GONE)
            views.setViewVisibility(R.id.widget_status_text, if (!appearance.showStatus || compactWidth) View.GONE else View.VISIBLE)

            views.setTextViewText(R.id.widget_cpu_value, WidgetStateStore.formatMetric(stats?.cpuLoad, stats?.cpuTemp))
            views.setTextViewText(R.id.widget_gpu_value, WidgetStateStore.formatMetric(stats?.gpuLoad, stats?.gpuTemp))
            views.setTextViewText(
                R.id.widget_ram_value,
                if (stats != null) WidgetStateStore.formatMemory(stats.memUsedMb, stats.memTotalMb) else "–",
            )

            val barVis = if (compactHeight || !appearance.showDetails) View.GONE else View.VISIBLE
            views.setViewVisibility(R.id.widget_cpu_bar, barVis)
            views.setViewVisibility(R.id.widget_gpu_bar, barVis)
            views.setViewVisibility(R.id.widget_ram_bar, barVis)

            views.setProgressBar(R.id.widget_cpu_bar, 100, (stats?.cpuLoad ?: 0).coerceIn(0, 100), false)
            views.setProgressBar(R.id.widget_gpu_bar, 100, (stats?.gpuLoad ?: 0).coerceIn(0, 100), false)
            views.setProgressBar(
                R.id.widget_ram_bar,
                100,
                if (stats != null) WidgetStateStore.memoryPercent(stats.memUsedMb, stats.memTotalMb) else 0,
                false,
            )

            if (previewMode) return views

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
                    200_000 + widgetId * 10,
                    open.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                    PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                ),
            )

            val refreshIntent = Intent(context, MediaWidgetService::class.java)
                .putExtra(MediaWidgetService.EXTRA_REFRESH_WIDGET_ID, widgetId)
                .putExtra(MediaWidgetService.EXTRA_INCLUDE_STATS, true)
            val refreshPi = PendingIntent.getForegroundService(
                context,
                200_000 + widgetId * 10 + 1,
                refreshIntent,
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
            )
            views.setOnClickPendingIntent(R.id.widget_refresh, refreshPi)
            views.setOnClickPendingIntent(R.id.widget_status_text, refreshPi)
            views.setOnClickPendingIntent(R.id.widget_status_dot, refreshPi)
            return views
        }
    }
}
