using LingCat.Protocol.V1;

namespace LingCat.ClientProtocol;

public static class ChatApi
{
    public static Task<GetMyChatsResponse> GetMyChatsAsync(SendRpcAsync send, string afterChatId = "",
        uint limit = 0, CancellationToken cancellationToken = default) =>
        ClientRpc.RequestAsync(send, new PackageRequest { GetMyChats = new() { AfterChatId = afterChatId, Limit = limit } },
            reply => reply.GetMyChats, cancellationToken);

    public static Task<DirectChatInfo> GetOrCreateDirectChatAsync(SendRpcAsync send, Guid peerUserId,
        CancellationToken cancellationToken = default) =>
        ClientRpc.RequestAsync(send, new PackageRequest { GetOrCreateDirectChat = new() { PeerUserId = peerUserId.ToString("D") } },
            reply => reply.GetOrCreateDirectChat?.Chat, cancellationToken);

    public static Task<GetChatMessagesResponse> GetChatMessagesAsync(SendRpcAsync send, Guid chatId, long afterSequence = 0,
        uint limit = 0, CancellationToken cancellationToken = default) =>
        ClientRpc.RequestAsync(send, new PackageRequest
        {
            GetChatMessages = new() { ChatId = chatId.ToString("D"), AfterSequence = afterSequence, Limit = limit }
        }, reply => reply.GetChatMessages, cancellationToken);

    public static Task<ChatMessageInfo> SendChatMessageAsync(SendRpcAsync send, SendChatMessageRequest message,
        CancellationToken cancellationToken = default) =>
        ClientRpc.RequestAsync(send, new PackageRequest { SendChatMessage = message },
            reply => reply.SendChatMessage?.Message, cancellationToken);
}
