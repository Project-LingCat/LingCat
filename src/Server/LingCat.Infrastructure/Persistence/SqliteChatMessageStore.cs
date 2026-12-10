using System.Collections.Immutable;

using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Messaging.Application;
using LingCat.Modules.Messaging.Domain;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class SqliteChatMessageStore(IDbContextFactory<LingCatDbContext> contextFactory, TimeProvider clock)
    : IChatMessageStore
{
    public async Task<SendMessageResult> SendAsync(Guid chatId, Guid senderId, Guid clientMessageId, string text,
        ImmutableArray<MessageEntity> entities, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        connection.DefaultTimeout = 5;
        db.Database.SetCommandTimeout(5);
        await db.Database.OpenConnectionAsync(cancellationToken);
        // Reserve the SQLite writer before reading the cursor or the idempotency key.
        await using var transaction = connection.BeginTransaction(deferred: false);
        await db.Database.UseTransactionAsync(transaction, cancellationToken);

        var direct = await ForParticipant(db, chatId, senderId).Include(chat => chat.Chat)
            .SingleOrDefaultAsync(cancellationToken);
        if (direct is null) return new(SendMessageStatus.NotFound);

        var existing = await db.Messages.AsNoTracking().SingleOrDefaultAsync(message => message.ChatId == chatId
            && message.SenderId == senderId && message.ClientMessageId == clientMessageId, cancellationToken);
        if (existing is not null)
        {
            return string.Equals(existing.Text, text, StringComparison.Ordinal) && existing.Entities.SequenceEqual(entities)
                ? new(SendMessageStatus.Success, existing)
                : new(SendMessageStatus.Conflict);
        }

        var resources = entities.Where(entity => entity.Attachment is not null)
            .Select(entity => entity.Attachment!.ResourceId).Distinct().ToArray();
        if (resources.Length != 0 && await db.Set<MediaResource>()
            .CountAsync(resource => resource.OwnerId == senderId && resources.Contains(resource.Id), cancellationToken) != resources.Length)
        {
            return new(SendMessageStatus.NotFound);
        }

        var now = clock.GetUtcNow();
        var id = Guid.NewGuid();
        var sequence = direct.Chat.RecordMessage(id, now);
        var message = Message.Create(id, chatId, senderId, clientMessageId, sequence, text, entities, now);
        db.Messages.Add(message);
        db.AddRange(resources.Select(resource => new MessageMediaReference(id, resource)));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(SendMessageStatus.Success, message, new(direct.UserAId, direct.UserBId));
    }

    public async Task<ChatMessagePage?> ReadAsync(Guid chatId, Guid callerId, long afterSequence, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterSequence);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IChatMessageStore.MaxPageSize);

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var page = await ForParticipant(db, chatId, callerId).AsNoTracking().Select(chat => new
        {
            Messages = db.Messages.Where(message => message.ChatId == chat.ChatId && message.Sequence > afterSequence)
                .OrderBy(message => message.Sequence).Take(limit + 1).ToList()
        }).SingleOrDefaultAsync(cancellationToken);
        if (page is null) return null;

        var hasMore = page.Messages.Count > limit;
        if (hasMore) page.Messages.RemoveAt(limit);
        return new(page.Messages, page.Messages.Count == 0 ? afterSequence : page.Messages[^1].Sequence, hasMore);
    }

    private static IQueryable<DirectChat> ForParticipant(LingCatDbContext db, Guid chatId, Guid userId) =>
        db.DirectChats.Where(chat => chat.ChatId == chatId && (chat.UserAId == userId || chat.UserBId == userId));
}
