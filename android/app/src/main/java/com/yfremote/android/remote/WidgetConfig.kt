package com.yfremote.android.remote

import android.content.Context
import android.widget.RemoteViews
import com.yfremote.android.R

/** Design-Auswahl pro Homescreen-Widget (konfigurierbar in WidgetConfigActivity). */
enum class WidgetTheme(
    val id: String,
    val labelRes: Int,
    val bgDrawableRes: Int,
    val tileDrawableRes: Int,
    val primaryButtonDrawableRes: Int,
    val textColor: Int?,
    val mutedColor: Int?,
    val onAccentColor: Int?,
) {
    SYSTEM(
        id = "system",
        labelRes = R.string.widget_theme_system,
        bgDrawableRes = R.drawable.widget_background,
        tileDrawableRes = R.drawable.widget_tile_bg,
        primaryButtonDrawableRes = R.drawable.widget_primary_button,
        textColor = null,
        mutedColor = null,
        onAccentColor = null,
    ),
    DARK(
        id = "dark",
        labelRes = R.string.widget_theme_dark,
        bgDrawableRes = R.drawable.widget_bg_dark,
        tileDrawableRes = R.drawable.widget_tile_bg_dark,
        primaryButtonDrawableRes = R.drawable.widget_primary_button_dark,
        textColor = 0xFFE8EEF8.toInt(),
        mutedColor = 0xFF9AACC6.toInt(),
        onAccentColor = 0xFF7DD3FC.toInt(),
    ),
    LIGHT(
        id = "light",
        labelRes = R.string.widget_theme_light,
        bgDrawableRes = R.drawable.widget_bg_light,
        tileDrawableRes = R.drawable.widget_tile_bg_light,
        primaryButtonDrawableRes = R.drawable.widget_primary_button_light,
        textColor = 0xFF0F172A.toInt(),
        mutedColor = 0xFF475569.toInt(),
        onAccentColor = 0xFF0369A1.toInt(),
    ),
    AMOLED(
        id = "amoled",
        labelRes = R.string.widget_theme_amoled,
        bgDrawableRes = R.drawable.widget_bg_amoled,
        tileDrawableRes = R.drawable.widget_tile_bg_amoled,
        primaryButtonDrawableRes = R.drawable.widget_primary_button_amoled,
        textColor = 0xFFF1F5F9.toInt(),
        mutedColor = 0xFF94A3B8.toInt(),
        onAccentColor = 0xFF7DD3FC.toInt(),
    ),
    ;

    companion object {
        fun byId(id: String?): WidgetTheme = entries.firstOrNull { it.id == id } ?: SYSTEM
    }
}

/** Visuelle Einstellungen pro Widget: Theme, Hintergrund-Deckkraft und Anzeige-Optionen. */
data class WidgetAppearance(
    val theme: WidgetTheme = WidgetTheme.SYSTEM,
    val opacityPercent: Int = 100,
    val showStatus: Boolean = true,
    val showDetails: Boolean = true,
) {
    /** Alpha-Wert 0..255 fuer ImageView.setImageAlpha auf der Hintergrund-Ebene. */
    val backgroundAlpha: Int
        get() = ((opacityPercent.coerceIn(30, 100) * 255) / 100).coerceIn(76, 255)

    fun applyBackground(views: RemoteViews) {
        views.setImageViewResource(R.id.widget_bg_layer, theme.bgDrawableRes)
        views.setInt(R.id.widget_bg_layer, "setImageAlpha", backgroundAlpha)
    }

    fun applyTextColors(
        views: RemoteViews,
        primaryIds: IntArray = intArrayOf(),
        mutedIds: IntArray = intArrayOf(),
    ) {
        theme.textColor?.let { c -> primaryIds.forEach { views.setTextColor(it, c) } }
        theme.mutedColor?.let { c -> mutedIds.forEach { views.setTextColor(it, c) } }
    }

    fun applyIconTint(views: RemoteViews, iconIds: IntArray, useOnAccent: Boolean = false) {
        val color = if (useOnAccent) theme.onAccentColor else theme.textColor
        if (color != null) {
            iconIds.forEach { views.setInt(it, "setColorFilter", color) }
        }
    }

    fun applyMutedIconTint(views: RemoteViews, iconIds: IntArray) {
        theme.mutedColor?.let { c -> iconIds.forEach { views.setInt(it, "setColorFilter", c) } }
    }

    companion object {
        val OPACITY_OPTIONS = listOf(100, 85, 70, 50)
    }
}

/** Schnellaktionen fuer das Schnellaktionen-Widget (QuickActionsWidget). */
enum class QuickAction(
    val id: String,
    val labelRes: Int,
    val iconRes: Int,
    val wsType: String?,
    val tintedByTheme: Boolean = true,
) {
    LOCK("lock", R.string.widget_action_lock, R.drawable.ic_widget_lock, "lock"),
    SLEEP("sleep", R.string.widget_action_sleep, R.drawable.ic_widget_sleep, "sleep"),
    DISPLAY_OFF("displayOff", R.string.widget_action_display_off, R.drawable.ic_widget_display_off, "displayOff"),
    SHUTDOWN("shutdown", R.string.widget_action_shutdown, R.drawable.ic_widget_shutdown, "shutdown", tintedByTheme = false),
    RESTART("restart", R.string.widget_action_restart, R.drawable.ic_widget_restart, "restart", tintedByTheme = false),
    WAKE("wake", R.string.widget_action_wake, R.drawable.ic_widget_wake, null, tintedByTheme = false),
    ;

    companion object {
        val DEFAULT = listOf(LOCK, SLEEP, DISPLAY_OFF, SHUTDOWN)

        fun byId(id: String): QuickAction? = entries.firstOrNull { it.id == id }
    }
}

/**
 * Konfiguration pro Homescreen-Widget (Ziel-PC, Design/Optionen und fuer Schnellaktionen die Buttons).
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

    fun appearance(widgetId: Int): WidgetAppearance = WidgetAppearance(
        theme = WidgetTheme.byId(prefs.getString(themeKey(widgetId), null)),
        opacityPercent = prefs.getInt(opacityKey(widgetId), 100).coerceIn(30, 100),
        showStatus = prefs.getBoolean(showStatusKey(widgetId), true),
        showDetails = prefs.getBoolean(showDetailsKey(widgetId), true),
    )

    fun setAppearance(widgetId: Int, appearance: WidgetAppearance) {
        prefs.edit()
            .putString(themeKey(widgetId), appearance.theme.id)
            .putInt(opacityKey(widgetId), appearance.opacityPercent.coerceIn(30, 100))
            .putBoolean(showStatusKey(widgetId), appearance.showStatus)
            .putBoolean(showDetailsKey(widgetId), appearance.showDetails)
            .apply()
    }

    fun remove(widgetId: Int) {
        prefs.edit()
            .remove(deviceKey(widgetId))
            .remove(actionsKey(widgetId))
            .remove(themeKey(widgetId))
            .remove(opacityKey(widgetId))
            .remove(showStatusKey(widgetId))
            .remove(showDetailsKey(widgetId))
            .apply()
    }

    fun resolveDevice(widgetId: Int, devices: RemoteDevices = RemoteDevices(context)): RemoteDevice? =
        resolveDevice(devices.load(), deviceUrl(widgetId), devices.lastUrl)

    companion object {
        private const val PREFS = "widget_config"
        private fun deviceKey(widgetId: Int) = "device:$widgetId"
        private fun actionsKey(widgetId: Int) = "actions:$widgetId"
        private fun themeKey(widgetId: Int) = "theme:$widgetId"
        private fun opacityKey(widgetId: Int) = "opacity:$widgetId"
        private fun showStatusKey(widgetId: Int) = "showStatus:$widgetId"
        private fun showDetailsKey(widgetId: Int) = "showDetails:$widgetId"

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
