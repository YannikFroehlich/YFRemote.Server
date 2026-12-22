package com.yfremote.android.remote

import com.yfremote.android.remote.ClipboardSendActivity.Companion.isNewCopy
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardSendActivityTest {

    private val copiedAfter = 100_000L

    @Test
    fun `copying the same text again counts as new`() {
        assertTrue(isNewCopy(copiedAt = copiedAfter + 50, copiedAfter = copiedAfter, sentCopyAt = copiedAfter - 20_000))
    }

    @Test
    fun `a copy is sent once although click and toast both report it`() {
        assertFalse(isNewCopy(copiedAt = copiedAfter + 50, copiedAfter = copiedAfter, sentCopyAt = copiedAfter + 50))
    }

    @Test
    fun `old content is not sent when nothing was copied yet`() {
        assertFalse(isNewCopy(copiedAt = copiedAfter - 60_000, copiedAfter = copiedAfter, sentCopyAt = 0))
    }

    @Test
    fun `content without a time is sent`() {
        assertTrue(isNewCopy(copiedAt = 0, copiedAfter = copiedAfter, sentCopyAt = 0))
    }
}
