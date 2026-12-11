package io.github.moonleeeaf.lingcat.prototype;

import static org.junit.Assert.*;

import java.io.IOException;
import java.util.ArrayList;

import lingcat.v1.RpcV1;
import org.junit.Test;

public final class ChatTimelineTest {
    @Test public void pushesAndSendRepliesDoNotSkipDisconnectedHistory() throws Exception {
        var timeline = new ChatTimeline("chat");
        timeline.merge(message(3));
        timeline.merge(message(3));
        assertEquals(0, timeline.cursor());
        assertTrue(timeline.hasGap());
        assertTrue(timeline.messages().isEmpty());

        timeline.mergePage(0, page(1, true, message(1)));
        assertEquals(1, timeline.cursor());
        timeline.mergePage(1, page(3, false, message(2), message(3)));
        assertEquals(3, timeline.cursor());
        assertFalse(timeline.hasGap());
        assertEquals(java.util.Arrays.asList(message(1), message(2), message(3)), new ArrayList<>(timeline.messages()));

        timeline.merge(message(4).toBuilder().setChatId("another chat").build());
        assertEquals(3, timeline.cursor());
    }

    @Test public void invalidHistoryCannotAdvanceCursor() {
        var timeline = new ChatTimeline("chat");
        assertThrows(IOException.class, () -> timeline.mergePage(0, page(3, false, message(1), message(3))));
        assertEquals(0, timeline.cursor());
        assertTrue(timeline.messages().isEmpty());
    }

    private static RpcV1.ChatMessageInfo message(long sequence) {
        return RpcV1.ChatMessageInfo.newBuilder().setChatId("chat").setSequence(sequence)
            .setMessageId("id-" + sequence).build();
    }

    private static RpcV1.GetChatMessagesResponse page(long cursor, boolean more, RpcV1.ChatMessageInfo... entries) {
        return RpcV1.GetChatMessagesResponse.newBuilder().setNextAfterSequence(cursor).setHasMore(more)
            .addAllMessages(java.util.Arrays.asList(entries)).build();
    }
}
