namespace LingCat.Modules.Chat.Domain.Entities;

public sealed class DirectChat
{
    private DirectChat()
    {
    }

    public Guid ChatId { get; private set; }

    public Guid UserAId { get; private set; }

    public Guid UserBId { get; private set; }

    public Chat Chat { get; private set; } = null!;

    public static DirectChat Create(Guid firstUserId, Guid secondUserId, DateTimeOffset now)
    {
        var (userAId, userBId) = NormalizeParticipants(firstUserId, secondUserId);
        var chat = new Chat(now);

        return new DirectChat
        {
            ChatId = chat.Id,
            UserAId = userAId,
            UserBId = userBId,
            Chat = chat
        };
    }

    public static (Guid UserAId, Guid UserBId) NormalizeParticipants(Guid firstUserId, Guid secondUserId)
    {
        if (firstUserId == Guid.Empty)
        {
            throw new ArgumentException("用户 ID 不能为空。", nameof(firstUserId));
        }

        if (secondUserId == Guid.Empty)
        {
            throw new ArgumentException("用户 ID 不能为空。", nameof(secondUserId));
        }

        // 自聊是合法会话，双方 ID 可以相同。
        return firstUserId.CompareTo(secondUserId) <= 0
            ? (firstUserId, secondUserId)
            : (secondUserId, firstUserId);
    }
}
