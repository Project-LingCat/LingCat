package io.github.moonleeeaf.lingcat.prototype;

import com.google.protobuf.ByteString;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;

import lingcat.v1.RpcV1;

// Called only on the app's serial account worker.
final class AccountSession implements AutoCloseable {
    private long handle;
    private long events;

    void connect(AccountStore.Account account, byte[] loginKey) throws Exception {
        close();
        handle = NativeBridge.openHttpSession(account.address().getBytes(StandardCharsets.UTF_8),
            AccountStore.decodeKey(account.publicKey()));
        if (handle <= 0) throw new IOException("Could not verify the server or open the encrypted session (" + handle + ").");
        try {
            var result = send(RpcV1.PackageRequest.newBuilder().setUserLogin(RpcV1.UserLoginRequest.newBuilder()
                .setUserId(account.userId()).setLoginKey(ByteString.copyFrom(loginKey))).build());
            if (!result.hasUserLogin() || !account.userId().equals(result.getUserLogin().getUserId()))
                throw new IOException("Unexpected login response.");
        } catch (Exception ex) {
            close();
            throw ex;
        }
    }

    List<RpcV1.MyChatInfo> chats() throws Exception {
        var chats = new ArrayList<RpcV1.MyChatInfo>();
        var cursors = new HashSet<String>();
        String cursor = "";
        do {
            var response = send(RpcV1.PackageRequest.newBuilder().setGetMyChats(
                RpcV1.GetMyChatsRequest.newBuilder().setAfterChatId(cursor)).build());
            if (!response.hasGetMyChats()) throw new IOException("Unexpected conversation response.");
            var page = response.getGetMyChats();
            chats.addAll(page.getChatsList());
            cursor = page.getNextAfterChatId();
            if (!cursor.isEmpty() && !cursors.add(cursor)) throw new IOException("Invalid conversation cursor.");
        } while (!cursor.isEmpty());
        chats.sort((a, b) -> Long.compare(b.getLastActivityAtUnixMs(), a.getLastActivityAtUnixMs()));
        return chats;
    }

    long openEvents(AccountStore.Account account, byte[] loginKey) {
        byte[] login = RpcV1.UserLoginRequest.newBuilder().setUserId(account.userId())
            .setLoginKey(ByteString.copyFrom(loginKey)).build().toByteArray();
        try {
            events = NativeBridge.openWebSocketSession(account.address().getBytes(StandardCharsets.UTF_8),
                AccountStore.decodeKey(account.publicKey()), login);
            return events;
        } finally { java.util.Arrays.fill(login, (byte) 0); }
    }

    RpcV1.GetChatMessagesResponse history(String chatId, long after) throws Exception {
        var response = send(RpcV1.PackageRequest.newBuilder().setGetChatMessages(
            RpcV1.GetChatMessagesRequest.newBuilder().setChatId(chatId).setAfterSequence(after)).build());
        if (!response.hasGetChatMessages()) throw new IOException("Unexpected history response.");
        return response.getGetChatMessages();
    }

    RpcV1.ChatMessageInfo sendText(String chatId, String clientId, String text) throws Exception {
        var response = send(RpcV1.PackageRequest.newBuilder().setSendChatMessage(RpcV1.SendChatMessageRequest.newBuilder()
            .setChatId(chatId).setClientMessageId(clientId).setText(text)).build());
        if (!response.hasSendChatMessage() || !response.getSendChatMessage().hasMessage())
            throw new IOException("Unexpected send response.");
        return response.getSendChatMessage().getMessage();
    }

    private RpcV1.PackageResponse send(RpcV1.PackageRequest request) throws Exception {
        byte[] bytes = request.toByteArray();
        byte[] reply;
        try { reply = NativeBridge.sendHttpRequest(handle, bytes); }
        finally { java.util.Arrays.fill(bytes, (byte) 0); }
        if (reply == null) {
            close();
            throw new IOException("Encrypted session ended. Select the account to reconnect.");
        }
        var response = RpcV1.PackageResponse.parseFrom(reply);
        if (response.hasError()) throw new IOException("Server rejected request: " + response.getError().getCode());
        return response;
    }

    @Override public void close() {
        long eventHandle = events;
        events = 0;
        if (eventHandle > 0) NativeBridge.closeWebSocketSession(eventHandle);
        long current = handle;
        handle = 0;
        if (current > 0) NativeBridge.closeHttpSession(current);
    }
}
