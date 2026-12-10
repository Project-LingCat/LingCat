namespace LingCat.Modules.Chat.Application;

public sealed record MyChatSummary(Guid ChatId, DateTimeOffset LastActivityAt, long LastMessageSequence,
    MyChatDetails Details);

public abstract record MyChatDetails;

public sealed record MyDirectChatDetails(Guid PeerUserId) : MyChatDetails;
public sealed record MyGroupChatDetails(Guid GroupId, string Name) : MyChatDetails;

public interface IMyChatQuery
{
    const int MaxPageSize = 64;

    Task<IReadOnlyList<MyChatSummary>> ListAsync(Guid callerId, Guid? afterChatId, int limit,
        CancellationToken cancellationToken);
}
