package com.yfremote.android.server

// Wie Models/DevicePermissions.cs, ohne Benachrichtigungen: die schickt die App nur an einen PC. Die
// Namen (klein geschrieben) stehen in devices.json und in der access-Nachricht, nicht umbenennen.
enum class DevicePermission(val title: String, val description: String) {
    MEDIA("Medien", "Wiedergabe und Lautstärke."),
    INPUT("Maus und Tastatur", "Tippen, Wischen und Text. Damit lässt sich dieses Gerät voll bedienen."),
    SCREEN("Bildschirm", "Das Bild dieses Geräts, solange du es freigibst."),
    FILES("Dateien", "Dateien senden und angebotene laden."),
    CLIPBOARD("Zwischenablage", "Lesen und schreiben."),
    SYSTEM("Gerät und Apps", "Sperren, Apps und Links öffnen."),
    ;

    val wireName: String get() = name.lowercase()

    companion object {
        val ALL: Set<DevicePermission> = entries.toSet()

        fun parse(names: Collection<String>): Set<DevicePermission> = entries.filter { it.wireName in names }.toSet()

        fun describe(permissions: Set<DevicePermission>): String = when (permissions) {
            emptySet<DevicePermission>() -> "Kein Zugriff"
            setOf(MEDIA) -> "Nur Medien"
            ALL -> "Vollzugriff"
            else -> "${permissions.size} von ${ALL.size} Rechten"
        }
    }
}
