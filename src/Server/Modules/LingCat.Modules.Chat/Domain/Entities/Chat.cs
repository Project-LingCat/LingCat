namespace LingCat.Modules.Chat.Domain.Entities;

public sealed class Chat
{
    private Chat()
    {
    }

    internal Chat(DateTimeOffset now, ChatType type = ChatType.Direct)
    {
        Id = Guid.NewGuid();
        Type = type;
        CreatedAt = now.ToUniversalTime();
        LastActivityAt = CreatedAt;
    }

    public static Chat CreateGroup(DateTimeOffset now) => new(now, ChatType.Group);

    public Guid Id { get; private set; }

    public ChatType Type { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset LastActivityAt { get; private set; }

    public Guid? LastMessageId { get; private set; }

    public long LastMessageSequence { get; private set; }

    public long RecordMessage(Guid messageId, DateTimeOffset sentAt)
    {
        LastMessageSequence = checked(LastMessageSequence + 1);
        LastMessageId = messageId;
        if (sentAt > LastActivityAt) LastActivityAt = sentAt.ToUniversalTime();
        return LastMessageSequence;
    }
}
