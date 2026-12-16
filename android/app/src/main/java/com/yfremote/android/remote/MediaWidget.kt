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

// Medien-Widget auf dem Startbildschirm: Wiedergabe, Titel, Lautstaerke und Verbindungsstatus des
// gewaehlten (oder zuletzt geoeffneten) Geraets, ohne die App zu oeffnen. Alle Netzaktionen laufen
// ueber MediaWidgetService, damit Android ab 15 dem Prozess nicht das Netz sperrt.
class MediaWidget : AppWidgetProvider() {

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
        const val EXTRA_KEY = "key"
        private const val COMPACT_WIDTH_DP = 220
        private const val TRACK_HEIGHT_DP = 90
        private val BUTTONS = mapOf(
            R.id.widget_volume_down to "VOLUME_DOWN",
            R.id.widget_previous to "MEDIA_PREVIOUS",
            R.id.widget_play_pause to "MEDIA_PLAY_PAUSE",
            R.id.widget_next to "MEDIA_NEXT",
            R.id.widget_volume_up to "VOLUME_UP",
        )
        val KEYS = BUTTONS.values.toSet()

        /** Neu zeichnen, wenn sich Zielgeraet, Status oder Wiedergabe geaendert haben. */
        fun refresh(context: Context) {
            val manager = AppWidgetManager.getInstance(context)
            val ids = manager.getAppWidgetIds(ComponentName(context, MediaWidget::class.java))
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
            val views = RemoteViews(context.packageName, R.layout.widget_media)
            val config = WidgetConfig(context)
            val device = if (previewMode) overrideDevice else config.resolveDevice(widgetId)
            val appearance = overrideAppearance ?: config.appearance(widgetId)
            val stateStore = WidgetStateStore(context)
            val cachedState = device?.let { stateStore.get(it.url) }
            val media = cachedState?.media ?: if (previewMode) {
                WidgetStateStore.MediaSnapshot("Instant Crush", "Daft Punk", playing = true, volume = 68, muted = false, updatedAtMs = 0L)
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
            val minHeight = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT, if (previewMode) 110 else 60) ?: 60
            val compactWidth = minWidth in 1 until COMPACT_WIDTH_DP

            appearance.applyBackground(views)
            appearance.applyTextColors(
                views,
                primaryIds = intArrayOf(R.id.widget_name),
                mutedIds = intArrayOf(R.id.widget_status_text, R.id.widget_volume_text, R.id.widget_track),
            )
            appearance.applyIconTint(
                views,
                intArrayOf(R.id.widget_volume_down, R.id.widget_previous, R.id.widget_next, R.id.widget_volume_up),
            )
            appearance.applyIconTint(views, intArrayOf(R.id.widget_play_pause), useOnAccent = true)
            views.setInt(R.id.widget_play_pause, "setBackgroundResource", appearance.theme.primaryButtonDrawableRes)

            views.setTextViewText(
                R.id.widget_name,
                device?.name ?: if (previewMode) "Mein PC" else context.getString(R.string.widget_no_device),
            )
            views.setImageViewResource(R.id.widget_status_dot, WidgetStateStore.statusDotRes(status))
            views.setTextViewText(R.id.widget_status_text, context.getString(WidgetStateStore.statusLabelRes(status)))
            views.setViewVisibility(R.id.widget_status_area, if (appearance.showStatus) View.VISIBLE else View.GONE)
            views.setViewVisibility(R.id.widget_status_text, if (compactWidth) View.GONE else View.VISIBLE)

            val volumeText = WidgetStateStore.formatVolume(media, context.getString(R.string.widget_volume_muted))
            if (appearance.showDetails && volumeText != null && !compactWidth) {
                views.setTextViewText(R.id.widget_volume_text, volumeText)
                views.setViewVisibility(R.id.widget_volume_text, View.VISIBLE)
            } else {
                views.setViewVisibility(R.id.widget_volume_text, View.GONE)
            }

            val track = WidgetStateStore.formatTrack(media)
            val showTrack = appearance.showDetails && track != null && (minHeight >= TRACK_HEIGHT_DP || minHeight == 0)
            if (showTrack) {
                views.setTextViewText(R.id.widget_track, track)
                views.setViewVisibility(R.id.widget_track, View.VISIBLE)
            } else {
                views.setViewVisibility(R.id.widget_track, View.GONE)
            }

            val playPauseIcon = when (media?.playing) {
                true -> R.drawable.ic_widget_pause
                false -> if (media.title != null) R.drawable.ic_widget_play else R.drawable.ic_widget_play_pause
                null -> R.drawable.ic_widget_play_pause
            }
            views.setImageViewResource(R.id.widget_play_pause, playPauseIcon)

            val volumeVis = if (compactWidth) View.GONE else View.VISIBLE
            views.setViewVisibility(R.id.widget_volume_down, volumeVis)
            views.setViewVisibility(R.id.widget_volume_up, volumeVis)

            if (previewMode) return views

            // Tippen auf den Namen oeffnet die Oberflaeche des Geraets, ohne Geraet die App.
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
                    widgetId * 100,
                    open.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                    PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                ),
            )

            // Tippen auf den Status verbindet neu und aktualisiert Titel & Lautstaerke.
            val refreshIntent = Intent(context, MediaWidgetService::class.java)
                .putExtra(MediaWidgetService.EXTRA_REFRESH_WIDGET_ID, widgetId)
                .putExtra(MediaWidgetService.EXTRA_INCLUDE_STATS, false)
            views.setOnClickPendingIntent(
                R.id.widget_status_area,
                PendingIntent.getForegroundService(
                    context,
                    widgetId * 100 + 1,
                    refreshIntent,
                    PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                ),
            )

            BUTTONS.entries.forEachIndexed { index, (id, key) ->
                val intent = Intent(context, MediaWidgetService::class.java)
                    .putExtra(EXTRA_KEY, key)
                    .putExtra(MediaWidgetService.EXTRA_WIDGET_ID, widgetId)
                views.setOnClickPendingIntent(
                    id,
                    PendingIntent.getForegroundService(
                        context,
                        widgetId * 100 + 10 + index,
                        intent,
                        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                    ),
                )
            }
            return views
        }
    }
}
