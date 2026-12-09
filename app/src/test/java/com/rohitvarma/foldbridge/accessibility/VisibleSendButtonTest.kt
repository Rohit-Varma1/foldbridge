package com.rohitvarma.foldbridge.accessibility

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class VisibleSendButtonTest {
    @Test
    fun acceptsComposerSendLabelsWithoutMatchingUnrelatedActions() {
        assertTrue("Send".isSendLabel())
        assertTrue(" send message ".isSendLabel())
        assertTrue("Send message to Claude".isSendLabel())
        assertTrue("Submit".isSendLabel())
        assertTrue("Submit prompt".isSendLabel())
        assertFalse("Send gift".isSendLabel())
        assertFalse("Sender details".isSendLabel())
        assertFalse(null.isSendLabel())
    }

    @Test
    fun acceptsTokenizedSendResourceIds() {
        assertTrue("com.openai.chatgpt:id/send_button".isSendResourceId())
        assertTrue("com.anthropic.claude:id/submitButton".isSendResourceId())
        assertTrue("mSendButton".isSendResourceId())
        assertFalse("com.example:id/resend_button".isSendResourceId())
        assertFalse("com.example:id/sender_avatar".isSendResourceId())
        assertFalse(null.isSendResourceId())
    }

    @Test
    fun acceptsButtonBesideFocusedEditor() {
        val editor = NodeBounds(100, 800, 900, 960)

        assertTrue(isNearEditorSendPosition(editor, NodeBounds(820, 820, 940, 940)))
        assertFalse(isNearEditorSendPosition(editor, NodeBounds(10, 820, 90, 940)))
        assertFalse(isNearEditorSendPosition(editor, NodeBounds(820, 100, 940, 220)))
    }
}
