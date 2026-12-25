package com.yfremote.android.remote

import io.ktor.server.application.install
import io.ktor.server.engine.embeddedServer
import io.ktor.server.netty.Netty
import io.ktor.server.routing.routing
import io.ktor.server.websocket.WebSockets
import io.ktor.server.websocket.webSocket
import io.ktor.websocket.Frame
import io.ktor.websocket.readText
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.concurrent.thread
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class RemoteClientTest {

    // Zwei schnelle Tipps auf Widget oder Schnellkachel: jeder laeuft in einem eigenen Thread.
    @Test
    fun macrosForTheSameDeviceRunOneAfterTheOther() {
        val received = CopyOnWriteArrayList<String>()
        val server = embeddedServer(Netty, port = 0, host = "127.0.0.1") {
            install(WebSockets)
            routing {
                webSocket("/ws") {
                    for (frame in incoming) {
                        val action = JSONObject((frame as Frame.Text).readText())
                        received += action.getString("text")
                        delay(50)
                        val answer = JSONObject().put("requestId", action.getString("requestId")).put("success", true)
                        send(Frame.Text(answer.toString()))
                    }
                }
            }
        }.start()
        try {
            val port = runBlocking { server.resolvedConnectors().first().port }
            val device = RemoteDevice("http://127.0.0.1:$port", "PC")
            val results = CopyOnWriteArrayList<RemoteClient.Result>()
            listOf("a", "b").map { text ->
                val step = RemoteButton.Step(JSONObject().put("type", "text").put("text", text), 0)
                thread { results += RemoteClient(device, "token").sendSteps(listOf(step, step, step)) }
            }.forEach { it.join(20_000) }

            assertEquals(listOf(RemoteClient.Result.Ok, RemoteClient.Result.Ok), results.toList())
            assertTrue("gemischt: $received", received.joinToString("") in setOf("aaabbb", "bbbaaa"))
        } finally {
            server.stop(0, 0)
        }
    }
}
