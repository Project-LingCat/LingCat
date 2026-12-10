namespace LingCat.Modules.Chat.Domain.Entities;

public sealed class Chat
{
    private Chat()
    {
    }

    internal Chat(DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Type = ChatType.Direct;
        CreatedAt = now.ToUniversalTime();
        LastActivityAt = CreatedAt;
    }

    public Guid Id { get; private set; }

    public ChatType Type { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset LastActivityAt { get; private set; }
}
