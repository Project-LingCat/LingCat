package io.github.moonleeeaf.lingcat.prototype;

import java.io.IOException;
import java.util.Collection;
import java.util.HashSet;
import java.util.TreeMap;

import lingcat.v1.RpcV1;

// UI-thread state. The highest observed sequence is not a safe history cursor.
final class ChatTimeline {
    private final String chatId;
    private final TreeMap<Long, RpcV1.ChatMessageInfo> messages = new TreeMap<>();
    private final HashSet<String> ids = new HashSet<>();
    private long cursor;

    ChatTimeline(String chatId) { this.chatId = chatId; }
    long cursor() { return cursor; }
    Collection<RpcV1.ChatMessageInfo> messages() { return messages.headMap(cursor, true).values(); }
    boolean hasGap() { return !messages.isEmpty() && messages.lastKey() > cursor; }

    void merge(RpcV1.ChatMessageInfo message) {
        if (!chatId.equals(message.getChatId()) || message.getSequence() <= 0 || message.getMessageId().isEmpty()
            || messages.containsKey(message.getSequence()) || !ids.add(message.getMessageId())) return;
        messages.put(message.getSequence(), message);
        while (cursor < Long.MAX_VALUE && messages.containsKey(cursor + 1)) cursor++;
    }

    void mergePage(long after, RpcV1.GetChatMessagesResponse page) throws IOException {
        long expected = after;
        for (var message : page.getMessagesList()) {
            if (!chatId.equals(message.getChatId()) || message.getMessageId().isEmpty()
                || expected == Long.MAX_VALUE || message.getSequence() != ++expected)
                throw new IOException("Unexpected history sequence.");
        }
        if (page.getNextAfterSequence() != expected || (page.getHasMore() && expected == after))
            throw new IOException("Invalid history cursor.");
        for (var message : page.getMessagesList()) merge(message);
        if (cursor < expected) throw new IOException("History conflicts with a previously received message.");
    }
}
