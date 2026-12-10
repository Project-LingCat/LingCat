using System.Collections.Immutable;

using LingCat.Modules.Messaging.Domain;

namespace LingCat.Modules.Messaging.Application;

public enum SendMessageStatus { Success, NotFound, Conflict }

public sealed record SendMessageResult(SendMessageStatus Status, Message? Message = null,
    IReadOnlyList<Guid>? NewMessageRecipients = null);

public sealed record ChatMessagePage(IReadOnlyList<Message> Messages, long NextAfterSequence, bool HasMore);

public interface IChatMessageStore
{
    const int MaxPageSize = 8;

    Task<SendMessageResult> SendAsync(Guid chatId, Guid senderId, Guid clientMessageId, string text,
        ImmutableArray<MessageEntity> entities, CancellationToken cancellationToken);

    Task<ChatMessagePage?> ReadAsync(Guid chatId, Guid callerId, long afterSequence, int limit,
        CancellationToken cancellationToken);
}
