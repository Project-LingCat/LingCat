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
        var query = db.DirectChats.AsNoTracking().Where(chat => chat.UserAId == callerId || chat.UserBId == callerId);
        if (afterChatId is Guid cursor)
            query = query.Where(chat => chat.ChatId.CompareTo(cursor) > 0);

        return await query.OrderBy(chat => chat.ChatId).Take(limit)
            .Select(chat => new MyChatSummary(chat.ChatId, chat.Chat.LastActivityAt, chat.Chat.LastMessageSequence,
                new MyDirectChatDetails(chat.UserAId == callerId ? chat.UserBId : chat.UserAId)))
            .ToListAsync(cancellationToken);
    }
}
