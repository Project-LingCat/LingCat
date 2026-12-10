using LingCat.Modules.Chat.Application;
using LingCat.Modules.Chat.Domain.Entities;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class SqliteDirectChatStore(
    IDbContextFactory<LingCatDbContext> contextFactory,
    TimeProvider timeProvider) : IDirectChatStore
{
    private const int SqliteConstraintUnique = 2067;

    public async Task<DirectChat> GetOrCreateAsync(
        Guid callerId, Guid peerId, CancellationToken cancellationToken = default)
    {
        var (userAId, userBId) = DirectChat.NormalizeParticipants(callerId, peerId);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        Task<DirectChat?> FindPairAsync() => db.DirectChats.AsNoTracking()
            .Include(chat => chat.Chat)
            .SingleOrDefaultAsync(chat => chat.UserAId == userAId && chat.UserBId == userBId, cancellationToken);

        var existing = await FindPairAsync();
        if (existing is not null)
        {
            return existing;
        }

        var directChat = DirectChat.Create(callerId, peerId, timeProvider.GetUtcNow());
        db.DirectChats.Add(directChat);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return directChat;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException
            { SqliteExtendedErrorCode: SqliteConstraintUnique })
        {
            // 另一请求可能已创建同一用户对；SaveChanges 会回滚本次两条写入。
            var winner = await FindPairAsync();
            if (winner is null)
            {
                throw;
            }

            return winner;
        }
    }

    public async Task<DirectChat?> FindForParticipantAsync(
        Guid chatId, Guid callerId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.DirectChats.AsNoTracking()
            .Include(chat => chat.Chat)
            .SingleOrDefaultAsync(chat => chat.ChatId == chatId
                && (chat.UserAId == callerId || chat.UserBId == callerId), cancellationToken);
    }
}
