using LingCat.Modules.Chat.Application;

using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class SqliteMyChatQuery(IDbContextFactory<LingCatDbContext> contexts) : IMyChatQuery
{
    public async Task<IReadOnlyList<MyChatSummary>> ListAsync(Guid callerId, Guid? afterChatId, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IMyChatQuery.MaxPageSize + 1);

        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var direct = db.DirectChats.Where(chat => chat.UserAId == callerId || chat.UserBId == callerId)
            .Select(chat => new
            {
                chat.ChatId, chat.Chat.LastActivityAt, chat.Chat.LastMessageSequence,
                PeerUserId = (Guid?)(chat.UserAId == callerId ? chat.UserBId : chat.UserAId),
                GroupId = (Guid?)null, Name = (string?)null
            });
        var groups = from member in db.GroupMembers
                     join room in db.Groups on member.GroupId equals room.Id
                     join chat in db.Chats on room.ChatId equals chat.Id
                     where member.UserId == callerId
                     select new
                     {
                         ChatId = chat.Id, chat.LastActivityAt, chat.LastMessageSequence,
                         PeerUserId = (Guid?)null, GroupId = (Guid?)room.Id, Name = (string?)room.Name
                     };
        var query = direct.Concat(groups);
        if (afterChatId is Guid cursor)
            query = query.Where(chat => chat.ChatId.CompareTo(cursor) > 0);

        var rows = await query.OrderBy(chat => chat.ChatId).Take(limit).ToListAsync(cancellationToken);
        return rows.Select(row => new MyChatSummary(row.ChatId, row.LastActivityAt, row.LastMessageSequence,
            row.PeerUserId is Guid peer ? new MyDirectChatDetails(peer) : new MyGroupChatDetails(row.GroupId!.Value, row.Name!)))
            .ToArray();
    }

}
