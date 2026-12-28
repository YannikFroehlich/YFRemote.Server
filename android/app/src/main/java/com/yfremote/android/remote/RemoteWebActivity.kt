package com.yfremote.android.remote

import android.Manifest
import android.app.Activity
import android.app.DownloadManager
import android.content.ContentValues
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Color
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.net.Uri
import android.net.http.SslError
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.MediaStore
import android.provider.Settings
import android.speech.RecognitionListener
import android.speech.RecognizerIntent
import android.speech.SpeechRecognizer
import android.util.Base64
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.webkit.JavascriptInterface
import android.webkit.PermissionRequest
import android.webkit.SslErrorHandler
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Toast
import androidx.core.view.WindowCompat
import com.yfremote.android.R
import com.yfremote.android.server.sanitizeFileName
import java.io.OutputStream
import java.net.URL
import java.security.cert.X509Certificate
import java.util.Locale
import javax.net.ssl.HttpsURLConnection
import org.json.JSONObject
import kotlin.math.PI
import kotlin.math.asin
import kotlin.math.atan2

// Laedt den Web-Client direkt vom gesteuerten Server - Kopplung (PIN), Tasten, Touchpad und
// Controller kommen so ohne eigenen Code in der App aus und bleiben immer auf dessen Stand.
class RemoteWebActivity : Activity() {

    private lateinit var webView: WebView
    private var fileCallback: ValueCallback<Array<Uri>>? = null
    private var fullscreenView: View? = null
    private var fullscreenCallback: WebChromeClient.CustomViewCallback? = null
    private var orientationWanted = false
    private var speech: SpeechRecognizer? = null
    private lateinit var media: RemoteMediaNotification
    private val ringStopped: () -> Unit = {
        webView.evaluateJavascript("dispatchEvent(new Event('yfremote-ring-stop'))", null)
    }
    // Nur auf Wunsch des Web-Clients: eine aeltere Oberflaeche ohne Gegenstelle bekaeme die Tasten nie.
    @Volatile
    private var captureVolumeKeys = false
    // Bridge-Aufrufe kommen auf einem eigenen Thread; webView.url duerfte dort nicht gelesen werden.
    @Volatile
    private var pageOrigin: String? = null
    // Sprache des Diktats, das auf die Mikrofon-Berechtigung wartet.
    private var pendingSpeechLang: String? = null
    // WebView-Mikrofonanfrage (Tab "Bildschirm"), die auf RECORD_AUDIO wartet.
    private var pendingAudioPermission: PermissionRequest? = null
    // Nativer Mikrofon-Stream (Tab "Bildschirm" ueber YFRemoteMic).
    private var nativeMic: NativeMicrophoneStreamer? = null
    // Handy als Webcam (Tab "Webcam" ueber YFRemoteCamera).
    private var nativeCamera: NativeCameraStreamer? = null
    private var pendingCameraStart: PendingCameraStart? = null
    private var pendingMicStart: PendingMicStart? = null
    @Volatile
    private var destroyed = false
    private var remoteOrigin: String? = null
    private var lightBars = false
    // Gepinnte CA eines HTTPS-PCs, null bei HTTP.
    @Volatile
    private var ca: X509Certificate? = null
    @Volatile
    private var caBase64: String? = null
    private val rotationMatrix = FloatArray(9)
    private val orientationListener = object : SensorEventListener {
        override fun onSensorChanged(event: SensorEvent) {
            SensorManager.getRotationMatrixFromVector(rotationMatrix, event.values)
            val (alpha, beta, gamma) = deviceOrientation(rotationMatrix)
            // Gleiche Form wie ein echtes deviceorientation-Ereignis - der Controller liest nur
            // beta und gamma (client/src/app/remote/gamepad/gamepad.component.ts, onOrientation).
            webView.evaluateJavascript(
                String.format(
                    Locale.ROOT,
                    "(()=>{const e=new Event('deviceorientation');Object.defineProperties(e,{alpha:{value:%.2f},beta:{value:%.2f},gamma:{value:%.2f}});dispatchEvent(e)})()",
                    alpha, beta, gamma,
                ),
                null,
            )
        }

        override fun onAccuracyChanged(sensor: Sensor, accuracy: Int) = Unit
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        title = intent.getStringExtra(EXTRA_NAME)
        val url = intent.getStringExtra(EXTRA_URL) ?: return finish()
        val origin = originOf(url)
        caBase64 = intent.getStringExtra(EXTRA_CA)
        ca = caBase64?.let { runCatching { PinnedCa.parse(Base64.decode(it, Base64.DEFAULT)) }.getOrNull() }
        media = RemoteMediaNotification(this, title?.toString(), ::sendMedia)
        PhoneRinger.addStopListener(ringStopped)
        remoteOrigin = origin
        RemoteDevices(this).setLast(origin)
        if (origin == RemoteDevices.USB_URL) {
            lockMaxRefreshRate()
        }

        // Chromium friert eine unsichtbare Seite nach etwa einer Minute ein: Danach kamen keine
        // Medien-Meldungen mehr an, und die Benachrichtigung blieb auf dem alten Stand. Solange sie
        // zu sehen ist, gilt das WebView darum weiter als sichtbar (das Netz haelt RemoteMediaService).
        webView = object : WebView(this) {
            override fun onWindowVisibilityChanged(visibility: Int) =
                super.onWindowVisibilityChanged(if (media.isShowing) View.VISIBLE else visibility)
        }.apply {
            setBackgroundColor(getColor(R.color.brand_background))
            // Ab Android 14 startet das System bei S-Pen-Strichen sonst die Handschrifterkennung im WebView.
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                isAutoHandwritingEnabled = false
            }
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            // index.html und brand-mark.png haben keinen Hash im Namen - aus dem Cache kaeme nach
            // einem Update des Zielgeraets noch die alte Oberflaeche. Im LAN kostet frisch laden nichts.
            settings.cacheMode = WebSettings.LOAD_NO_CACHE
            webViewClient = object : WebViewClient() {
                override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) {
                    pageOrigin = originOf(url)
                    captureVolumeKeys = false
                    if (pageOrigin != origin) {
                        stopNativeMic()
                    }
                    // Auch beim Neuladen: die neue Seite weiss nichts von der laufenden Kamera.
                    stopNativeCamera()
                }

                override fun onPageFinished(view: WebView, url: String) = copyToken()

                // Der lokalen CA des PCs vertraut Android nicht. Durchgelassen wird nur das Zielgeraet,
                // nur mit dem Fehler "unbekannte CA" und nur, wenn sein Zertifikat von der gepinnten CA
                // stammt; abgelaufen, falscher Host und alles andere bleibt gesperrt.
                override fun onReceivedSslError(view: WebView, handler: SslErrorHandler, error: SslError) {
                    val pinned = ca
                    val leaf = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) error.certificate.x509Certificate else null
                    val onlyUntrusted = error.hasError(SslError.SSL_UNTRUSTED) && OTHER_SSL_ERRORS.none(error::hasError)
                    if (pinned != null && leaf != null && onlyUntrusted && originOf(error.url) == origin && PinnedCa.issued(leaf, pinned)) {
                        handler.proceed()
                    } else {
                        handler.cancel()
                    }
                }
            }
            addJavascriptInterface(DownloadBridge(origin), "YFRemoteDownloads")
            addJavascriptInterface(SensorBridge(), "YFRemoteSensors")
            addJavascriptInterface(DeviceBridge(), "YFRemoteDevice")
            addJavascriptInterface(SpeechBridge(), "YFRemoteSpeech")
            addJavascriptInterface(MediaBridge(origin), "YFRemoteMedia")
            addJavascriptInterface(RingBridge(origin), "YFRemoteRing")
            addJavascriptInterface(MicBridge(origin), "YFRemoteMic")
            addJavascriptInterface(CameraBridge(origin), "YFRemoteCamera")
            addJavascriptInterface(TabletBridge(origin), "YFRemoteTablet")
            addJavascriptInterface(DisplayBridge(origin), "YFRemoteDisplay")
            // Ohne onShowFileChooser tut ein <input type="file"> im WebView nichts ("Datei senden"),
            // ohne onShowCustomView lehnt das WebView requestFullscreen() ab ("Fullscreen is not
            // supported") - der Controller bliebe dann hochkant mit Browser-Rand.
            webChromeClient = object : WebChromeClient() {
                override fun onShowCustomView(view: View, callback: CustomViewCallback) {
                    if (fullscreenView != null) {
                        callback.onCustomViewHidden()
                        return
                    }
                    fullscreenView = view
                    fullscreenCallback = callback
                    (window.decorView as ViewGroup).addView(
                        view,
                        ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT),
                    )
                    setSystemBarsHidden(true)
                    // screen.orientation.lock() kann das WebView nicht; Vollbild verlangen nur der
                    // Controller und der Tab "Bildschirm", und beide gehoeren quer.
                    requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
                }

                override fun onHideCustomView() {
                    val view = fullscreenView ?: return
                    val callback = fullscreenCallback
                    fullscreenView = null
                    fullscreenCallback = null
                    (window.decorView as ViewGroup).removeView(view)
                    setSystemBarsHidden(false)
                    requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
                    callback?.onCustomViewHidden()
                }

                override fun onShowFileChooser(
                    view: WebView,
                    callback: ValueCallback<Array<Uri>>,
                    params: FileChooserParams,
                ): Boolean {
                    fileCallback?.onReceiveValue(null)
                    fileCallback = callback
                    return try {
                        startActivityForResult(params.createIntent(), FILE_REQUEST)
                        true
                    } catch (e: Exception) {
                        fileCallback = null
                        false
                    }
                }

                // Ohne onPermissionRequest lehnt WebView getUserMedia() immer ab (Mikrofon im Tab
                // "Bildschirm"). Durchgelassen wird nur Audio fuer genau das verbundene Zielgeraet.
                override fun onPermissionRequest(request: PermissionRequest) {
                    runOnUiThread {
                        if (!shouldGrantWebAudioPermission(request.origin?.toString(), origin, request.resources)) {
                            request.deny()
                            return@runOnUiThread
                        }
                        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
                            request.grant(arrayOf(PermissionRequest.RESOURCE_AUDIO_CAPTURE))
                        } else {
                            pendingAudioPermission?.deny()
                            pendingAudioPermission = request
                            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), WEB_AUDIO_REQUEST)
                        }
                    }
                }

                override fun onPermissionRequestCanceled(request: PermissionRequest) {
                    runOnUiThread {
                        if (pendingAudioPermission === request) {
                            pendingAudioPermission = null
                        }
                    }
                }
            }
        }
        setContentView(webView)
        webView.loadUrl(url)
    }

    // Startet den nativen 120-Hz-Zeichentablett-Modus (MediaCodec -> SurfaceView + nativer S-Pen)
    // direkt aus dem Web-Client (client/src/app/remote/drawing-tablet.component.ts).
    private inner class TabletBridge(private val origin: String) {
        @JavascriptInterface
        fun isAvailable(): Boolean = pageOrigin == origin

        @JavascriptInterface
        fun open(
            token: String,
            monitor: String?,
            pressureCurve: String,
            barrelEraser: Boolean,
            quality: String,
            themeJson: String? = null,
        ): Boolean {
            if (pageOrigin != origin || token.isEmpty()) return false
            runOnUiThread {
                val intent = Intent(this@RemoteWebActivity, TabletActivity::class.java)
                    .putExtra(TabletActivity.EXTRA_ORIGIN, origin)
                    .putExtra(TabletActivity.EXTRA_TOKEN, token)
                    .putExtra(TabletActivity.EXTRA_CA, caBase64)
                    .putExtra(TabletActivity.EXTRA_MONITOR, monitor)
                    .putExtra(TabletActivity.EXTRA_PRESSURE_CURVE, pressureCurve)
                    .putExtra(TabletActivity.EXTRA_BARREL_ERASERS, barrelEraser)
                    .putExtra(TabletActivity.EXTRA_QUALITY, quality)
                    .putExtra(TabletActivity.EXTRA_THEME_JSON, themeJson)
                startActivity(intent)
            }
            return true
        }
    }

    // Startet den nativen 120-Hz-Zweitmonitor-Modus (MediaCodec -> SurfaceView ueber /screen/video/raw)
    // direkt aus dem Web-Client (client/src/app/remote/extended-display.component.ts).
    private inner class DisplayBridge(private val origin: String) {
        @JavascriptInterface
        fun isAvailable(): Boolean = pageOrigin == origin

        @JavascriptInterface
        fun open(
            token: String,
            monitor: String?,
            quality: String,
            fps: Int,
            themeJson: String? = null,
        ): Boolean {
            if (pageOrigin != origin || token.isEmpty()) return false
            runOnUiThread {
                val intent = Intent(this@RemoteWebActivity, TabletActivity::class.java)
                    .putExtra(TabletActivity.EXTRA_MODE, TabletActivity.MODE_DISPLAY)
                    .putExtra(TabletActivity.EXTRA_ORIGIN, origin)
                    .putExtra(TabletActivity.EXTRA_TOKEN, token)
                    .putExtra(TabletActivity.EXTRA_CA, caBase64)
                    .putExtra(TabletActivity.EXTRA_MONITOR, monitor)
                    .putExtra(TabletActivity.EXTRA_QUALITY, quality)
                    .putExtra(TabletActivity.EXTRA_FPS, fps.coerceIn(30, 120))
                    .putExtra(TabletActivity.EXTRA_THEME_JSON, themeJson)
                startActivity(intent)
            }
            return true
        }
    }

    // "Laden" bei einem Datei-Angebot: Der Web-Client holt die Datei per fetch und speichert sie als
    // blob:-Link - das kann das WebView nicht. Er ruft stattdessen hierher auf
    // (client/src/app/remote/file-transfer.service.ts, DOWNLOAD_BRIDGE).
    private inner class DownloadBridge(private val origin: String) {
        @JavascriptInterface
        fun download(url: String, token: String, fileName: String): Boolean {
            // Das Token geht nur an das Geraet, dessen Oberflaeche hier geladen ist.
            if (!url.startsWith("$origin/files/")) return false
            // Unter Android 10 braeuchte der Download-Ordner die Speicher-Berechtigung.
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return false

            val name = sanitizeFileName(fileName)
            // Der DownloadManager kennt die gepinnte CA nicht - HTTPS laedt die App selbst.
            ca?.let { pinned ->
                Thread { downloadPinned(url, token, name, pinned) }.start()
                return true
            }
            return try {
                getSystemService(DownloadManager::class.java).enqueue(
                    DownloadManager.Request(Uri.parse(url))
                        .addRequestHeader("Authorization", "Bearer $token")
                        .setTitle(name)
                        .setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED)
                        .setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, "YFRemote/$name"),
                )
                true
            } catch (e: Exception) {
                false
            }
        }

        // Exporte (Stile, Layout-Profile) und Bilder aus der PC-Zwischenablage entstehen erst im
        // Web-Client - es gibt keine URL zum Laden, also kommt der Inhalt als Base64 mit
        // (client/src/app/remote/file-transfer.service.ts, FILE_SAVER).
        @JavascriptInterface
        fun save(fileName: String, mimeType: String, base64: String): Boolean {
            // Nur die Oberflaeche des Zielgeraets, keine Seite hinter einem Link darauf.
            if (pageOrigin != origin) return false
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return false

            return saveToDownloads(sanitizeFileName(fileName), mimeType) { it.write(Base64.decode(base64, Base64.DEFAULT)) }
        }
    }

    private fun downloadPinned(url: String, token: String, name: String, pinned: X509Certificate) {
        val saved = try {
            val connection = URL(url).openConnection() as HttpsURLConnection
            connection.sslSocketFactory = PinnedCa.sslContext(pinned).socketFactory
            connection.setRequestProperty("Authorization", "Bearer $token")
            try {
                connection.responseCode == 200 &&
                    saveToDownloads(name, connection.contentType ?: "application/octet-stream") { output ->
                        connection.inputStream.use { it.copyTo(output) }
                    }
            } finally {
                connection.disconnect()
            }
        } catch (e: Exception) {
            false
        }
        if (!saved) {
            runOnUiThread { Toast.makeText(this, "Download fehlgeschlagen", Toast.LENGTH_SHORT).show() }
        }
    }

    private fun saveToDownloads(name: String, mimeType: String, write: (OutputStream) -> Unit): Boolean {
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, name)
            put(MediaStore.MediaColumns.MIME_TYPE, mimeType)
            put(MediaStore.MediaColumns.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/YFRemote")
        }
        val uri = contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: return false
        return try {
            contentResolver.openOutputStream(uri)!!.use(write)
            runOnUiThread {
                Toast.makeText(this@RemoteWebActivity, "Gespeichert in Download/YFRemote", Toast.LENGTH_SHORT).show()
            }
            true
        } catch (e: Exception) {
            contentResolver.delete(uri, null, null)
            false
        }
    }

    // Neigungssteuerung im Controller: Ueber http://<LAN-IP> gibt das WebView keine
    // Bewegungssensoren heraus (nur in sicheren Kontexten), also liest die App sie selbst
    // (client/src/app/remote/gamepad/gamepad.component.ts, ORIENTATION_BRIDGE).
    private inner class SensorBridge {
        @JavascriptInterface
        fun setOrientationEnabled(enabled: Boolean) {
            runOnUiThread {
                orientationWanted = enabled
                updateOrientationSensor(resumed = true)
            }
        }
    }

    // Vorbelegung des Geraetenamens beim Koppeln: Ein Browser erfaehrt den Namen nie, der Web-Client
    // schluege sonst nur "Android-Geraet" vor (client/src/app/remote/pairing-gate.component.ts,
    // DEVICE_NAME_BRIDGE).
    private inner class DeviceBridge {
        @JavascriptInterface
        fun name(): String =
            Settings.Global.getString(contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL

        // Hintergrund des gewaehlten Designs (client/src/app/remote/theme.ts): Status- und
        // Navigationsleiste sehen damit durchsichtig aus.
        @JavascriptInterface
        fun setBarColor(css: String) {
            val color = parseCssColor(css) ?: return
            runOnUiThread { if (!destroyed && pageOrigin == remoteOrigin) paintBars(color or 0xFF000000.toInt()) }
        }
    }

    @Suppress("DEPRECATION") // Bis targetSdk 34 der einzige Weg.
    private fun paintBars(color: Int) {
        window.statusBarColor = color
        window.navigationBarColor = color
        lightBars = Color.luminance(color) > 0.5f
        applyBarIcons()
    }

    private fun applyBarIcons() = WindowCompat.getInsetsController(window, window.decorView).run {
        isAppearanceLightStatusBars = lightBars
        isAppearanceLightNavigationBars = lightBars
    }

    // Diktieren: Ueber http://<LAN-IP> gibt das WebView kein Mikrofon heraus (nur in sicheren
    // Kontexten), also erkennt die App selbst (client/src/app/remote/touchpad/touchpad.component.ts,
    // SPEECH_BRIDGE). Ergebnisse gehen als 'yfremote-speech'-Ereignis an die Seite zurueck.
    private inner class SpeechBridge {
        @JavascriptInterface
        fun start(lang: String) = runOnUiThread { startSpeech(lang) }

        @JavascriptInterface
        fun stop() = runOnUiThread { speech?.stopListening() }
    }

    // Media-Benachrichtigung (RemoteMediaNotification), nur fuer die Oberflaeche des Zielgeraets.
    private inner class MediaBridge(private val origin: String) {
        @JavascriptInterface
        fun update(json: String) {
            val status = runCatching { JSONObject(json) }.getOrNull() ?: return
            runOnUiThread { if (pageOrigin == origin) media.update(status) }
        }

        @JavascriptInterface
        fun cover(dataUrl: String) = runOnUiThread { if (pageOrigin == origin) media.cover(dataUrl) }

        @JavascriptInterface
        fun clear() = runOnUiThread { media.clear() }

        // Lautstaerketasten des Handys gehen an das Zielgeraet (oder blaettern im Praesentationsmodus).
        @JavascriptInterface
        fun captureVolumeKeys(enabled: Boolean) {
            captureVolumeKeys = enabled && pageOrigin == origin
        }
    }

    // "Gerät klingeln lassen" (PhoneRinger), nur fuer die Oberflaeche des Zielgeraets.
    private inner class RingBridge(private val origin: String) {
        @JavascriptInterface
        fun start() = runOnUiThread { if (pageOrigin == origin) PhoneRinger.start(this@RemoteWebActivity) }

        @JavascriptInterface
        fun stop() {
            PhoneRinger.stop()
        }
    }

    // Handy-Mikrofon im Tab "Bildschirm": WebView verweigert getUserMedia/WebSocket ueber
    // selbstsigniertes HTTPS und HTTP - nativ per AudioRecord + OkHttp (mit PinnedCa) laeuft es
    // unabhaengig von der WebView-TLS-Pruefung (client/src/app/remote/phone-microphone.ts).
    private inner class MicBridge(private val origin: String) {
        @JavascriptInterface
        fun isAvailable(): Boolean = pageOrigin == origin

        @JavascriptInterface
        fun start(token: String, sampleRate: Int): Boolean {
            if (pageOrigin != origin || token.isBlank()) return false
            val rate = if (sampleRate in 8000..96000) sampleRate else NativeMicrophoneStreamer.DEFAULT_SAMPLE_RATE
            runOnUiThread {
                if (destroyed || pageOrigin != origin) return@runOnUiThread
                startNativeMic(origin, token, rate)
            }
            return true
        }

        @JavascriptInterface
        fun setMuted(muted: Boolean) {
            runOnUiThread { nativeMic?.setMuted(muted) }
        }

        @JavascriptInterface
        fun stop() {
            runOnUiThread { stopNativeMic() }
        }
    }

    private fun startNativeMic(origin: String, token: String, sampleRate: Int) {
        stopNativeMic()
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            pendingMicStart = PendingMicStart(origin, token, sampleRate)
            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), NATIVE_MIC_REQUEST)
            return
        }
        lateinit var streamer: NativeMicrophoneStreamer
        streamer = NativeMicrophoneStreamer(
            origin = origin,
            ca = ca,
            token = token,
            requestedSampleRate = sampleRate,
            onStarted = {
                runOnUiThread {
                    if (!destroyed && nativeMic === streamer) {
                        sendMicEvent(JSONObject().put("type", "started"))
                    }
                }
            },
            onLevel = { level ->
                runOnUiThread {
                    if (!destroyed && nativeMic === streamer) {
                        sendMicEvent(JSONObject().put("type", "level").put("level", level))
                    }
                }
            },
            onError = { code, detail ->
                runOnUiThread {
                    if (!destroyed && nativeMic === streamer) {
                        nativeMic = null
                        val payload = JSONObject().put("type", "error").put("error", code)
                        if (!detail.isNullOrBlank()) payload.put("detail", detail)
                        sendMicEvent(payload)
                    }
                }
            },
            onClose = { reason ->
                runOnUiThread {
                    if (!destroyed && nativeMic === streamer) {
                        nativeMic = null
                        val payload = JSONObject().put("type", "close")
                        if (!reason.isNullOrBlank()) payload.put("reason", reason)
                        sendMicEvent(payload)
                    }
                }
            },
        )
        nativeMic = streamer
        streamer.start()
    }

    private fun stopNativeMic() {
        pendingMicStart = null
        val active = nativeMic
        nativeMic = null
        active?.stop()
    }

    private fun sendMicEvent(detail: JSONObject) {
        if (destroyed) return
        webView.evaluateJavascript(
            "dispatchEvent(new CustomEvent('yfremote-mic',{detail:$detail}))",
            null,
        )
    }

    // Handy als Webcam: im WebView gibt es getUserMedia ueber HTTP nicht, wie beim Mikrofon
    // (client/src/app/remote/phone-camera.ts).
    private inner class CameraBridge(private val origin: String) {
        @JavascriptInterface
        fun isAvailable(): Boolean =
            pageOrigin == origin && packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)

        @JavascriptInterface
        fun startWith(token: String, settings: String): Boolean = start(token, CameraSettings.parse(settings))

        @JavascriptInterface
        fun configure(settings: String) {
            val next = CameraSettings.parse(settings)
            runOnUiThread { nativeCamera?.configure { next } }
        }

        // Ab hier fuer die Oberflaeche aelterer PCs (bis v2.92), die nur diese vier kennt.
        @JavascriptInterface
        fun start(token: String, front: Boolean): Boolean =
            start(token, CameraSettings(lens = if (front) LENS_FRONT else LENS_BACK))

        @JavascriptInterface
        fun switchCamera() = runOnUiThread { nativeCamera?.switchCamera() }

        @JavascriptInterface
        fun setTorch(on: Boolean) = runOnUiThread { nativeCamera?.configure { it.copy(torch = on) } }

        @JavascriptInterface
        fun setZoom(zoom: Double) = runOnUiThread { nativeCamera?.configure { it.copy(zoom = zoom.toFloat()) } }

        private fun start(token: String, settings: CameraSettings): Boolean {
            if (pageOrigin != origin || token.isBlank()) return false
            runOnUiThread {
                if (!destroyed && pageOrigin == origin) startNativeCamera(origin, token, settings)
            }
            return true
        }

        @JavascriptInterface
        fun stop() = runOnUiThread { stopNativeCamera() }
    }

    private fun startNativeCamera(origin: String, token: String, settings: CameraSettings) {
        stopNativeCamera()
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            pendingCameraStart = PendingCameraStart(origin, token, settings)
            requestPermissions(arrayOf(Manifest.permission.CAMERA), NATIVE_CAMERA_REQUEST)
            return
        }
        lateinit var streamer: NativeCameraStreamer
        streamer = NativeCameraStreamer(this, origin, ca, token, settings) { event ->
            runOnUiThread {
                if (!destroyed && nativeCamera === streamer) {
                    if (event.optString("type") == "close") stopNativeCamera()
                    sendCameraEvent(event)
                }
            }
        }
        CameraService.start(this, title?.toString()) {
            stopNativeCamera()
            sendCameraEvent(JSONObject().put("type", "close").put("reason", "stopped"))
        }
        nativeCamera = streamer
        // Sonst sperrt sich das Handy mitten im Gespraech; ausschalten darf man das Display trotzdem.
        webView.keepScreenOn = true
        streamer.start()
    }

    private fun stopNativeCamera() {
        pendingCameraStart = null
        val active = nativeCamera
        nativeCamera = null
        if (::webView.isInitialized) webView.keepScreenOn = false
        if (active == null) return
        active.stop()
        CameraService.stop(this)
    }

    private fun sendCameraEvent(detail: JSONObject) {
        if (destroyed) return
        webView.evaluateJavascript("dispatchEvent(new CustomEvent('yfremote-camera',{detail:$detail}))", null)
    }

    private fun sendMedia(detail: JSONObject) {
        webView.evaluateJavascript("dispatchEvent(new CustomEvent('yfremote-media',{detail:$detail}))", null)
    }

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        val direction = when (event.keyCode) {
            KeyEvent.KEYCODE_VOLUME_UP -> "up"
            KeyEvent.KEYCODE_VOLUME_DOWN -> "down"
            else -> null
        }
        if (direction == null || !captureVolumeKeys) return super.dispatchKeyEvent(event)
        // Gedrueckt halten wiederholt ACTION_DOWN, wie am Handy selbst.
        if (event.action == KeyEvent.ACTION_DOWN) {
            sendMedia(JSONObject().put("type", "volume").put("direction", direction))
        }
        return true
    }

    private fun startSpeech(lang: String) {
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            pendingSpeechLang = lang
            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), AUDIO_REQUEST)
            return
        }
        if (!SpeechRecognizer.isRecognitionAvailable(this)) {
            sendSpeechError("service-not-allowed")
            return
        }
        val recognizer = speech ?: SpeechRecognizer.createSpeechRecognizer(this).also {
            it.setRecognitionListener(speechListener)
            speech = it
        }
        recognizer.startListening(
            Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH)
                .putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
                .putExtra(RecognizerIntent.EXTRA_LANGUAGE, lang)
                .putExtra(RecognizerIntent.EXTRA_PARTIAL_RESULTS, true),
        )
    }

    private val speechListener = object : RecognitionListener {
        override fun onPartialResults(partialResults: Bundle) = sendSpeechResult(partialResults)

        override fun onResults(results: Bundle) {
            sendSpeechResult(results)
            sendSpeech(JSONObject().put("type", "end"))
        }

        override fun onError(error: Int) {
            // ERROR_CLIENT kommt nur als Echo auf stopListening - die Seite hat dann schon aufgehoert.
            if (error == SpeechRecognizer.ERROR_CLIENT) return
            val name = when (error) {
                SpeechRecognizer.ERROR_INSUFFICIENT_PERMISSIONS -> "not-allowed"
                SpeechRecognizer.ERROR_NO_MATCH, SpeechRecognizer.ERROR_SPEECH_TIMEOUT -> "no-speech"
                else -> "network"
            }
            sendSpeechError(name)
        }

        override fun onReadyForSpeech(params: Bundle?) = Unit
        override fun onBeginningOfSpeech() = Unit
        override fun onRmsChanged(rmsdB: Float) = Unit
        override fun onBufferReceived(buffer: ByteArray?) = Unit
        override fun onEndOfSpeech() = Unit
        override fun onEvent(eventType: Int, params: Bundle?) = Unit
    }

    private fun sendSpeechResult(bundle: Bundle) {
        val text = bundle.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION)?.firstOrNull() ?: return
        sendSpeech(JSONObject().put("type", "result").put("text", text))
    }

    private fun sendSpeechError(error: String) {
        sendSpeech(JSONObject().put("type", "error").put("error", error))
        sendSpeech(JSONObject().put("type", "end"))
    }

    private fun sendSpeech(detail: JSONObject) {
        webView.evaluateJavascript(
            "dispatchEvent(new CustomEvent('yfremote-speech',{detail:$detail}))",
            null,
        )
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        val granted = grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED
        when (requestCode) {
            AUDIO_REQUEST -> {
                val lang = pendingSpeechLang ?: return
                pendingSpeechLang = null
                if (granted) {
                    startSpeech(lang)
                } else {
                    sendSpeechError("not-allowed")
                }
            }
            WEB_AUDIO_REQUEST -> {
                val request = pendingAudioPermission ?: return
                pendingAudioPermission = null
                if (granted) {
                    request.grant(arrayOf(PermissionRequest.RESOURCE_AUDIO_CAPTURE))
                } else {
                    request.deny()
                }
            }
            NATIVE_MIC_REQUEST -> {
                val pending = pendingMicStart ?: return
                pendingMicStart = null
                if (granted && !destroyed && pageOrigin == pending.origin) {
                    startNativeMic(pending.origin, pending.token, pending.sampleRate)
                } else {
                    sendMicEvent(JSONObject().put("type", "error").put("error", "mic-permission-denied"))
                }
            }
            NATIVE_CAMERA_REQUEST -> {
                val pending = pendingCameraStart ?: return
                pendingCameraStart = null
                if (granted && !destroyed && pageOrigin == pending.origin) {
                    startNativeCamera(pending.origin, pending.token, pending.settings)
                } else {
                    sendCameraEvent(JSONObject().put("type", "close").put("reason", "camera-denied"))
                }
            }
        }
    }

    private fun updateOrientationSensor(resumed: Boolean) {
        val sensors = getSystemService(SensorManager::class.java)
        sensors.unregisterListener(orientationListener)
        if (!orientationWanted || !resumed) return
        // Wie Chrome fuer deviceorientation: relativ, ohne Kompass (driftet nicht durch Magnete).
        val sensor = sensors.getDefaultSensor(Sensor.TYPE_GAME_ROTATION_VECTOR)
            ?: sensors.getDefaultSensor(Sensor.TYPE_ROTATION_VECTOR)
            ?: return
        sensors.registerListener(orientationListener, sensor, SensorManager.SENSOR_DELAY_GAME)
    }

    override fun onResume() {
        super.onResume()
        visibleOrigin = remoteOrigin
        updateOrientationSensor(resumed = true)
    }

    override fun onPause() {
        visibleOrigin = null
        updateOrientationSensor(resumed = false)
        // Koppeln und Entkoppeln passieren ohne Seitenwechsel - beim Verlassen ist der Stand aktuell.
        copyToken()
        super.onPause()
    }

    // Kopie des Pairing-Tokens fuer Teilen und Medien-Widget (RemoteClient). Nur von der Oberflaeche des
    // Zielgeraets selbst, und nur ein gemerktes: "Gerät merken" aus heisst auch hier nicht merken.
    private fun copyToken() {
        val origin = remoteOrigin ?: return
        if (pageOrigin != origin) return
        webView.evaluateJavascript("localStorage.getItem('$PAIRING_TOKEN_KEY')") { result ->
            if (pageOrigin != origin) return@evaluateJavascript
            val token = runCatching { org.json.JSONArray("[$result]").optString(0) }.getOrNull()
                ?.takeIf { result != "null" && it.isNotEmpty() }
            RemoteDevices(this).setToken(origin, token)
        }
        // Eigene Buttons fuer Widget und Schnellkacheln (ButtonWidget, ButtonTileService).
        webView.evaluateJavascript("localStorage.getItem('$BUTTON_LAYOUT_KEY')") { result ->
            if (pageOrigin != origin) return@evaluateJavascript
            val layout = runCatching { org.json.JSONArray("[$result]").optString(0) }.getOrNull()
                ?.takeIf { result != "null" }
            RemoteDevices(this).setButtons(origin, layout)
        }
    }

    @Suppress("DEPRECATION")
    private fun lockMaxRefreshRate() {
        val currentDisplay = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) display else windowManager.defaultDisplay
        val modes = currentDisplay?.supportedModes ?: return
        val active = currentDisplay.mode ?: return
        val best = modes
            .filter { it.physicalWidth == active.physicalWidth && it.physicalHeight == active.physicalHeight }
            .maxByOrNull { it.refreshRate }
            ?: modes.maxByOrNull { it.refreshRate }
            ?: return
        window.attributes = window.attributes.apply {
            preferredDisplayModeId = best.modeId
            preferredRefreshRate = best.refreshRate
        }
    }

    @Suppress("DEPRECATION") // systemUiVisibility: der Ersatz insetsController kam erst mit Android 11.
    private fun setSystemBarsHidden(hidden: Boolean) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            window.insetsController?.run {
                if (hidden) {
                    hide(WindowInsets.Type.systemBars())
                    systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
                } else {
                    show(WindowInsets.Type.systemBars())
                }
            }
        } else {
            window.decorView.systemUiVisibility = if (hidden) {
                View.SYSTEM_UI_FLAG_FULLSCREEN or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
            } else {
                0
            }
            // Vor Android 11 steckt die Farbe der Symbole im selben Feld.
            applyBarIcons()
        }
    }

    // Zurueck verlaesst zuerst das Vollbild, wie im Browser.
    @Deprecated("Activity ohne AndroidX - onBackPressed ist hier der einfachste Weg.")
    override fun onBackPressed() {
        if (fullscreenView != null) {
            webView.webChromeClient?.onHideCustomView()
        } else {
            @Suppress("DEPRECATION")
            super.onBackPressed()
        }
    }

    override fun onStart() {
        super.onStart()
        nativeCamera?.showPreview(true)
    }

    // Ohne CameraService nimmt Android einer App im Hintergrund die Kamera weg; so weiss es auch die Seite.
    override fun onStop() {
        if (CameraService.isRunning) {
            nativeCamera?.showPreview(false)
        } else if (nativeCamera != null) {
            stopNativeCamera()
            sendCameraEvent(JSONObject().put("type", "close").put("reason", "camera-background"))
        }
        super.onStop()
    }

    @Deprecated("Activity ohne AndroidX - onActivityResult ist hier der einzige Weg.")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode == FILE_REQUEST) {
            fileCallback?.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(resultCode, data))
            fileCallback = null
        }
        super.onActivityResult(requestCode, resultCode, data)
    }

    override fun onDestroy() {
        destroyed = true
        stopNativeMic()
        stopNativeCamera()
        pendingAudioPermission?.deny()
        pendingAudioPermission = null
        speech?.destroy()
        if (::media.isInitialized) media.release()
        // Klingeln laeuft weiter (Stopp in der Benachrichtigung), es kann auch vom Hintergrunddienst kommen.
        PhoneRinger.removeStopListener(ringStopped)
        // Ohne Adresse beendet onCreate sich, bevor es das WebView gibt.
        if (::webView.isInitialized) webView.destroy()
        super.onDestroy()
    }

    private data class PendingMicStart(
        val origin: String,
        val token: String,
        val sampleRate: Int,
    )

    private data class PendingCameraStart(val origin: String, val token: String, val settings: CameraSettings)

    companion object {
        const val EXTRA_URL = "url"
        const val EXTRA_NAME = "name"
        const val EXTRA_CA = "ca"

        /** Geraet, dessen Oberflaeche gerade zu sehen ist; dort zeigt die Seite Meldungen selbst an. */
        @Volatile
        var visibleOrigin: String? = null
            private set

        // client/src/app/remote/pairing.ts, PAIRING_TOKEN_STORAGE_KEY
        private const val PAIRING_TOKEN_KEY = "yfremote.pairingToken"
        // client/src/app/remote/button-layout.ts, BUTTON_LAYOUT_STORAGE_KEY
        private const val BUTTON_LAYOUT_KEY = "yfremote.buttonLayout"
        private val OTHER_SSL_ERRORS = listOf(
            SslError.SSL_NOTYETVALID,
            SslError.SSL_EXPIRED,
            SslError.SSL_IDMISMATCH,
            SslError.SSL_DATE_INVALID,
            SslError.SSL_INVALID,
        )
        private const val FILE_REQUEST = 1
        private const val AUDIO_REQUEST = 2
        private const val WEB_AUDIO_REQUEST = 3
        private const val NATIVE_MIC_REQUEST = 4
        private const val NATIVE_CAMERA_REQUEST = 5
    }
}

internal const val WEB_AUDIO_RESOURCE = "android.webkit.resource.AUDIO_CAPTURE"

internal fun normalizeOrigin(url: String): String? = runCatching {
    val uri = java.net.URI(url)
    val scheme = uri.scheme?.lowercase(Locale.ROOT) ?: return null
    val authority = uri.rawAuthority ?: return null
    "$scheme://$authority"
}.getOrNull()

internal fun shouldGrantWebAudioPermission(
    requestOrigin: String?,
    allowedOrigin: String?,
    resources: Array<out String>?,
): Boolean {
    if (requestOrigin.isNullOrBlank() || allowedOrigin.isNullOrBlank() || resources.isNullOrEmpty()) {
        return false
    }
    val request = normalizeOrigin(requestOrigin) ?: return false
    val allowed = normalizeOrigin(allowedOrigin) ?: return false
    return request == allowed && resources.contains(WEB_AUDIO_RESOURCE)
}

private fun originOf(url: String): String = Uri.parse(url).let { "${it.scheme}://${it.encodedAuthority}" }

/** Rotationsmatrix (zeilenweise, 3x3, aus SensorManager.getRotationMatrixFromVector) -> alpha, beta,
 *  gamma in Grad wie DeviceOrientationEvent, nach dem Rechenweg der W3C-Spezifikation (auch so in
 *  Chromium umgesetzt). */
internal fun deviceOrientation(r: FloatArray): Triple<Double, Double, Double> {
    val m = DoubleArray(9) { r[it].toDouble() }
    var alpha: Double
    var beta: Double
    val gamma: Double
    when {
        m[8] > 0 -> {
            alpha = atan2(-m[1], m[4])
            beta = asin(m[7].coerceIn(-1.0, 1.0))
            gamma = atan2(-m[6], m[8])
        }
        m[8] < 0 -> {
            alpha = atan2(m[1], -m[4])
            beta = -asin(m[7].coerceIn(-1.0, 1.0))
            beta += if (beta >= 0) -PI else PI
            gamma = atan2(m[6], -m[8])
        }
        m[6] > 0 -> {
            alpha = atan2(-m[1], m[4])
            beta = asin(m[7].coerceIn(-1.0, 1.0))
            gamma = -PI / 2
        }
        m[6] < 0 -> {
            alpha = atan2(m[1], -m[4])
            beta = -asin(m[7].coerceIn(-1.0, 1.0))
            beta += if (beta >= 0) -PI else PI
            gamma = -PI / 2
        }
        else -> {
            alpha = atan2(m[3], m[0])
            beta = if (m[7] > 0) PI / 2 else -PI / 2
            gamma = 0.0
        }
    }
    if (alpha < 0) alpha += 2 * PI
    return Triple(Math.toDegrees(alpha), Math.toDegrees(beta), Math.toDegrees(gamma))
}
