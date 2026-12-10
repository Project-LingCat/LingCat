using System.Collections.Immutable;
using System.Text;

namespace LingCat.Modules.Messaging.Domain;

public sealed class Message
{
    public const int MaxTextBytes = 1536;

    private Message() { }

    public Guid Id { get; private init; }
    public Guid ChatId { get; private init; }
    public Guid SenderId { get; private init; }
    public Guid ClientMessageId { get; private init; }
    public long Sequence { get; private init; }
    public string Text { get; private init; } = null!;
    public ImmutableArray<MessageEntity> Entities { get; private init; } = [];
    public DateTimeOffset CreatedAt { get; private init; }

    public static bool IsValidText(string text) => !string.IsNullOrWhiteSpace(text)
        && Encoding.UTF8.GetByteCount(text) <= MaxTextBytes;

    public static Message Create(Guid id, Guid chatId, Guid senderId, Guid clientMessageId, long sequence,
        string text, ImmutableArray<MessageEntity> entities, DateTimeOffset createdAt)
    {
        if (!IsValidText(text)) throw new ArgumentException("Invalid message text.", nameof(text));

        return new Message
        {
            Id = id, ChatId = chatId, SenderId = senderId, ClientMessageId = clientMessageId,
            Sequence = sequence, Text = text, Entities = entities, CreatedAt = createdAt.ToUniversalTime()
        };
    }
}
