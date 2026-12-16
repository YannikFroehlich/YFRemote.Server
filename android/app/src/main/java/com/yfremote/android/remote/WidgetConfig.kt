package com.yfremote.android.remote

import android.content.Context
import com.yfremote.android.R

/** Schnellaktionen fuer das Schnellaktionen-Widget (QuickActionsWidget). */
enum class QuickAction(
    val id: String,
    val labelRes: Int,
    val iconRes: Int,
    val wsType: String?,
) {
    LOCK("lock", R.string.widget_action_lock, R.drawable.ic_widget_lock, "lock"),
    SLEEP("sleep", R.string.widget_action_sleep, R.drawable.ic_widget_sleep, "sleep"),
    DISPLAY_OFF("displayOff", R.string.widget_action_display_off, R.drawable.ic_widget_display_off, "displayOff"),
    SHUTDOWN("shutdown", R.string.widget_action_shutdown, R.drawable.ic_widget_shutdown, "shutdown"),
    RESTART("restart", R.string.widget_action_restart, R.drawable.ic_widget_restart, "restart"),
    WAKE("wake", R.string.widget_action_wake, R.drawable.ic_widget_wake, null),
    ;

    companion object {
        val DEFAULT = listOf(LOCK, SLEEP, DISPLAY_OFF, SHUTDOWN)

        fun byId(id: String): QuickAction? = entries.firstOrNull { it.id == id }
    }
}

/**
 * Konfiguration pro Homescreen-Widget (Ziel-PC und fuer Schnellaktionen die gewaehlten Buttons).
 * `deviceUrl == null` bedeutet: automatisch das zuletzt in der App geoeffnete Geraet.
 */
class WidgetConfig(private val context: Context) {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun deviceUrl(widgetId: Int): String? = prefs.getString(deviceKey(widgetId), null)?.ifEmpty { null }

    fun setDeviceUrl(widgetId: Int, url: String?) {
        prefs.edit().apply {
            if (url.isNullOrBlank()) remove(deviceKey(widgetId)) else putString(deviceKey(widgetId), url)
        }.apply()
    }

    fun quickActions(widgetId: Int): List<QuickAction> =
        parseQuickActions(prefs.getString(actionsKey(widgetId), null))

    fun setQuickActions(widgetId: Int, actions: List<QuickAction>) {
        prefs.edit().putString(actionsKey(widgetId), serializeQuickActions(actions)).apply()
    }

    fun remove(widgetId: Int) {
        prefs.edit()
            .remove(deviceKey(widgetId))
            .remove(actionsKey(widgetId))
            .apply()
    }

    fun resolveDevice(widgetId: Int, devices: RemoteDevices = RemoteDevices(context)): RemoteDevice? =
        resolveDevice(devices.load(), deviceUrl(widgetId), devices.lastUrl)

    companion object {
        private const val PREFS = "widget_config"
        private fun deviceKey(widgetId: Int) = "device:$widgetId"
        private fun actionsKey(widgetId: Int) = "actions:$widgetId"

        /**
         * Ermittelt das Zielgeraet eines Widgets: bei expliziter Wahl genau dieses (auch null, wenn
         * entfernt); ohne Wahl das zuletzt geoeffnete Geraet oder das erste bekannte Geraet.
         */
        fun resolveDevice(
            devices: List<RemoteDevice>,
            configuredUrl: String?,
            lastUrl: String?,
        ): RemoteDevice? {
            if (configuredUrl != null) return devices.firstOrNull { it.url == configuredUrl }
            if (lastUrl != null) devices.firstOrNull { it.url == lastUrl }?.let { return it }
            return devices.firstOrNull()
        }

        fun parseQuickActions(raw: String?): List<QuickAction> {
            if (raw.isNullOrBlank()) return QuickAction.DEFAULT
            val parsed = raw.split(',').mapNotNull { QuickAction.byId(it.trim()) }.distinct()
            return parsed.ifEmpty { QuickAction.DEFAULT }
        }

        fun serializeQuickActions(actions: List<QuickAction>): String =
            actions.distinct().ifEmpty { QuickAction.DEFAULT }.joinToString(",") { it.id }
    }
}
