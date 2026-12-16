package com.yfremote.android.remote

import android.content.Context
import com.yfremote.android.R
import java.util.Locale
import org.json.JSONObject

/**
 * Zwischengespeicherter Verbindungs-, Medien- und Systemstatus pro PC fuer alle Homescreen-Widgets.
 * Wird bei Widget-Aktionen, beim expliziten Aktualisieren und durch RingListenerService gepflegt.
 */
class WidgetStateStore(private val context: Context) {

    enum class ConnectionStatus {
        UNKNOWN,
        CONNECTING,
        CONNECTED,
        DISCONNECTED,
        AUTH_REQUIRED,
    }

    data class MediaSnapshot(
        val title: String?,
        val artist: String?,
        val playing: Boolean,
        val volume: Int?,
        val muted: Boolean,
        val updatedAtMs: Long,
    )

    data class StatsSnapshot(
        val cpuLoad: Int?,
        val cpuTemp: Int?,
        val gpuLoad: Int?,
        val gpuTemp: Int?,
        val memUsedMb: Long,
        val memTotalMb: Long,
        val updatedAtMs: Long,
    )

    data class DeviceState(
        val status: ConnectionStatus = ConnectionStatus.UNKNOWN,
        val updatedAtMs: Long = 0L,
        val media: MediaSnapshot? = null,
        val stats: StatsSnapshot? = null,
    )

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun get(url: String): DeviceState = parseState(prefs.getString(url, null))

    /** Verbindungsstatus mit Live-Stand von RingListenerService abgeglichen, falls fuer diesen PC aktiv. */
    fun effectiveStatus(url: String): ConnectionStatus {
        val listener = RingListenerService.currentStatus(context)
        if (listener.deviceUrl == url) {
            when (listener.state) {
                RingListenerService.ConnectionState.CONNECTED -> return ConnectionStatus.CONNECTED
                RingListenerService.ConnectionState.CONNECTING -> return ConnectionStatus.CONNECTING
                RingListenerService.ConnectionState.AUTH_REQUIRED -> return ConnectionStatus.AUTH_REQUIRED
                RingListenerService.ConnectionState.DISABLED,
                RingListenerService.ConnectionState.NO_DEVICE,
                -> Unit
            }
        }
        return get(url).status
    }

    fun setStatus(url: String, status: ConnectionStatus, nowMs: Long = System.currentTimeMillis()) {
        val current = get(url)
        save(url, current.copy(status = status, updatedAtMs = nowMs))
    }

    fun updateSnapshot(
        url: String,
        status: ConnectionStatus,
        media: MediaSnapshot? = null,
        stats: StatsSnapshot? = null,
        nowMs: Long = System.currentTimeMillis(),
    ) {
        val current = get(url)
        save(
            url,
            current.copy(
                status = status,
                updatedAtMs = nowMs,
                media = media ?: current.media,
                stats = stats ?: current.stats,
            ),
        )
    }

    fun remove(url: String) = prefs.edit().remove(url).apply()

    private fun save(url: String, state: DeviceState) =
        prefs.edit().putString(url, serializeState(state)).apply()

    companion object {
        private const val PREFS = "widget_state"

        /** Aktualisiert alle vier Widget-Typen (z. B. nach Status- oder Geraeteaenderung). */
        fun refreshAllWidgets(context: Context) {
            MediaWidget.refresh(context)
            SystemStatsWidget.refresh(context)
            QuickActionsWidget.refresh(context)
            ButtonWidget.refresh(context)
        }

        fun statusLabelRes(status: ConnectionStatus): Int = when (status) {
            ConnectionStatus.CONNECTED -> R.string.widget_status_connected
            ConnectionStatus.CONNECTING -> R.string.widget_status_connecting
            ConnectionStatus.DISCONNECTED -> R.string.widget_status_disconnected
            ConnectionStatus.AUTH_REQUIRED -> R.string.widget_status_auth_required
            ConnectionStatus.UNKNOWN -> R.string.widget_status_unknown
        }

        fun statusDotRes(status: ConnectionStatus): Int = when (status) {
            ConnectionStatus.CONNECTED -> R.drawable.widget_status_ok
            ConnectionStatus.CONNECTING -> R.drawable.widget_status_warn
            ConnectionStatus.DISCONNECTED,
            ConnectionStatus.AUTH_REQUIRED,
            -> R.drawable.widget_status_error
            ConnectionStatus.UNKNOWN -> R.drawable.widget_status_unknown
        }

        internal fun statusFromResult(result: RemoteClient.Result): ConnectionStatus = when (result) {
            RemoteClient.Result.Ok,
            RemoteClient.Result.MediaOnly,
            RemoteClient.Result.TooLarge,
            is RemoteClient.Result.Failed,
            -> ConnectionStatus.CONNECTED
            RemoteClient.Result.NotPaired -> ConnectionStatus.AUTH_REQUIRED
            RemoteClient.Result.Unreachable -> ConnectionStatus.DISCONNECTED
        }

        fun parseMediaMessage(json: JSONObject, nowMs: Long = System.currentTimeMillis()): MediaSnapshot =
            MediaSnapshot(
                title = json.optString("title").ifBlank { null },
                artist = json.optString("artist").ifBlank { null },
                playing = json.optBoolean("playing", false),
                volume = if (json.has("volume") && !json.isNull("volume")) json.optInt("volume") else null,
                muted = json.optBoolean("muted", false),
                updatedAtMs = nowMs,
            )

        fun parseStatsMessage(json: JSONObject, nowMs: Long = System.currentTimeMillis()): StatsSnapshot =
            StatsSnapshot(
                cpuLoad = if (json.has("cpuLoad") && !json.isNull("cpuLoad")) json.optInt("cpuLoad") else null,
                cpuTemp = if (json.has("cpuTemperature") && !json.isNull("cpuTemperature")) json.optInt("cpuTemperature") else null,
                gpuLoad = if (json.has("gpuLoad") && !json.isNull("gpuLoad")) json.optInt("gpuLoad") else null,
                gpuTemp = if (json.has("gpuTemperature") && !json.isNull("gpuTemperature")) json.optInt("gpuTemperature") else null,
                memUsedMb = json.optLong("memoryUsedMb", 0L).coerceAtLeast(0L),
                memTotalMb = json.optLong("memoryTotalMb", 0L).coerceAtLeast(0L),
                updatedAtMs = nowMs,
            )

        fun formatMetric(load: Int?, temp: Int?): String = when {
            load != null && temp != null -> "$load % · $temp °C"
            load != null -> "$load %"
            temp != null -> "$temp °C"
            else -> "–"
        }

        fun formatMemory(usedMb: Long, totalMb: Long): String {
            if (totalMb <= 0L) return "–"
            val usedGb = usedMb / 1024.0
            val totalGb = totalMb / 1024.0
            return String.format(Locale.GERMAN, "%.1f / %.0f GB", usedGb, totalGb)
        }

        fun memoryPercent(usedMb: Long, totalMb: Long): Int =
            if (totalMb <= 0L) 0 else ((usedMb * 100L) / totalMb).toInt().coerceIn(0, 100)

        fun formatTrack(media: MediaSnapshot?): String? {
            val title = media?.title?.trim()?.ifEmpty { null } ?: return null
            val artist = media.artist?.trim()?.ifEmpty { null }
            return if (artist != null) "$artist – $title" else title
        }

        fun formatVolume(media: MediaSnapshot?, mutedLabel: String): String? {
            if (media == null) return null
            if (media.muted) return mutedLabel
            return media.volume?.let { "${it.coerceIn(0, 100)} %" }
        }

        fun parseState(raw: String?): DeviceState = runCatching {
            if (raw.isNullOrBlank()) return DeviceState()
            val obj = JSONObject(raw)
            val status = runCatching { ConnectionStatus.valueOf(obj.optString("status")) }
                .getOrDefault(ConnectionStatus.UNKNOWN)
            val mediaObj = obj.optJSONObject("media")
            val media = mediaObj?.let {
                MediaSnapshot(
                    title = it.optString("title").ifBlank { null },
                    artist = it.optString("artist").ifBlank { null },
                    playing = it.optBoolean("playing", false),
                    volume = if (it.has("volume") && !it.isNull("volume")) it.optInt("volume") else null,
                    muted = it.optBoolean("muted", false),
                    updatedAtMs = it.optLong("updatedAtMs", 0L),
                )
            }
            val statsObj = obj.optJSONObject("stats")
            val stats = statsObj?.let {
                StatsSnapshot(
                    cpuLoad = if (it.has("cpuLoad") && !it.isNull("cpuLoad")) it.optInt("cpuLoad") else null,
                    cpuTemp = if (it.has("cpuTemp") && !it.isNull("cpuTemp")) it.optInt("cpuTemp") else null,
                    gpuLoad = if (it.has("gpuLoad") && !it.isNull("gpuLoad")) it.optInt("gpuLoad") else null,
                    gpuTemp = if (it.has("gpuTemp") && !it.isNull("gpuTemp")) it.optInt("gpuTemp") else null,
                    memUsedMb = it.optLong("memUsedMb", 0L),
                    memTotalMb = it.optLong("memTotalMb", 0L),
                    updatedAtMs = it.optLong("updatedAtMs", 0L),
                )
            }
            DeviceState(status, obj.optLong("updatedAtMs", 0L), media, stats)
        }.getOrDefault(DeviceState())

        fun serializeState(state: DeviceState): String = JSONObject().apply {
            put("status", state.status.name)
            put("updatedAtMs", state.updatedAtMs)
            state.media?.let { m ->
                put(
                    "media",
                    JSONObject().apply {
                        putOpt("title", m.title)
                        putOpt("artist", m.artist)
                        put("playing", m.playing)
                        putOpt("volume", m.volume)
                        put("muted", m.muted)
                        put("updatedAtMs", m.updatedAtMs)
                    },
                )
            }
            state.stats?.let { s ->
                put(
                    "stats",
                    JSONObject().apply {
                        putOpt("cpuLoad", s.cpuLoad)
                        putOpt("cpuTemp", s.cpuTemp)
                        putOpt("gpuLoad", s.gpuLoad)
                        putOpt("gpuTemp", s.gpuTemp)
                        put("memUsedMb", s.memUsedMb)
                        put("memTotalMb", s.memTotalMb)
                        put("updatedAtMs", s.updatedAtMs)
                    },
                )
            }
        }.toString()
    }
}
