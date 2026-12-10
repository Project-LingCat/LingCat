namespace LingCat.Infrastructure.Persistence;

internal static class ChatMembership
{
    public static IQueryable<Guid> ChatIdsFor(this LingCatDbContext db, Guid user) =>
        db.DirectChats.Where(chat => chat.UserAId == user || chat.UserBId == user).Select(chat => chat.ChatId)
            .Union(from member in db.GroupMembers
                   join room in db.Groups on member.GroupId equals room.Id
                   where member.UserId == user
                   select room.ChatId);

    public static IQueryable<Guid> RecipientsFor(this LingCatDbContext db, Guid chatId) =>
        db.DirectChats.Where(chat => chat.ChatId == chatId).Select(chat => chat.UserAId)
            .Union(db.DirectChats.Where(chat => chat.ChatId == chatId).Select(chat => chat.UserBId))
            .Union(from room in db.Groups
                   join member in db.GroupMembers on room.Id equals member.GroupId
                   where room.ChatId == chatId
                   select member.UserId);
}
