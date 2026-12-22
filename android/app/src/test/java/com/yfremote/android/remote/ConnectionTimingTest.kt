package com.yfremote.android.remote

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class ConnectionTimingTest {

    @Test
    fun longTextGetsMoreTimeThanTheServerNeedsToTypeIt() {
        val text = JSONObject().put("type", "text").put("text", "a".repeat(500))

        assertEquals(56_000L, RemoteClient.confirmationTimeoutMs(text))
        assertEquals(6_000L, RemoteClient.confirmationTimeoutMs(JSONObject().put("type", "key")))
    }

    @Test
    fun tabletRetriesSlowlyOnlyWhenThePcRefusesTheDevice() {
        assertEquals(250L, retryDelayMs(null, 250))
        assertEquals(250L, retryDelayMs(503, 250))
        assertEquals(5_000L, retryDelayMs(401, 250))
        assertEquals(5_000L, retryDelayMs(403, 250))
        assertNotEquals(connectionProblem(null), connectionProblem(401))
    }
}
