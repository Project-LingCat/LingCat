package lingcat;

import java.io.IOException;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;

import lingcat.v1.RpcV1;

/** Chat RPCs to be called on the client's serial session worker. */
public final class ChatApi {
    private ChatApi() { }

    public static List<RpcV1.MyChatInfo> getMyChats(LingCatClientManager client) throws Exception {
        var chats = new ArrayList<RpcV1.MyChatInfo>();
        var cursors = new HashSet<String>();
        String cursor = "";
        do {
            var response = client.requestReadOnly(RpcV1.PackageRequest.newBuilder().setGetMyChats(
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

    public static RpcV1.GetChatMessagesResponse getChatMessages(LingCatClientManager client, String chatId, long after)
        throws Exception {
        var response = client.requestReadOnly(RpcV1.PackageRequest.newBuilder().setGetChatMessages(
            RpcV1.GetChatMessagesRequest.newBuilder().setChatId(chatId).setAfterSequence(after)).build());
        if (!response.hasGetChatMessages()) throw new IOException("Unexpected history response.");
        return response.getGetChatMessages();
    }

    public static RpcV1.ChatMessageInfo sendChatMessage(LingCatClientManager client, String chatId, String clientMessageId,
        String text) throws IOException {
        var response = client.request(RpcV1.PackageRequest.newBuilder().setSendChatMessage(RpcV1.SendChatMessageRequest.newBuilder()
            .setChatId(chatId).setClientMessageId(clientMessageId).setText(text)).build());
        if (!response.hasSendChatMessage() || !response.getSendChatMessage().hasMessage())
            throw new IOException("Unexpected send response.");
        return response.getSendChatMessage().getMessage();
    }
}
