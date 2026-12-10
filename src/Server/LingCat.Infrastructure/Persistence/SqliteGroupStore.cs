using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Groups.Application;
using LingCat.Modules.Groups.Domain;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class SqliteGroupStore(IDbContextFactory<LingCatDbContext> contexts, TimeProvider clock) : IGroupStore
{
    public async Task<Group> CreateAsync(Guid owner, string name, CancellationToken ct)
    {
        name = name.Trim();
        if (!Group.IsValidName(name)) throw new ArgumentException("Invalid group name.", nameof(name));
        await using var db = await contexts.CreateDbContextAsync(ct);
        var chat = Chat.CreateGroup(clock.GetUtcNow());
        var group = new Group(Guid.NewGuid(), chat.Id, owner, name);
        db.AddRange(chat, group, new GroupMember(group.Id, owner));
        await db.SaveChangesAsync(ct);
        return group;
    }

    public async Task<bool> AddMemberAsync(Guid owner, Guid groupId, Guid user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.Groups.AnyAsync(group => group.Id == groupId && group.OwnerId == owner, ct)) return false;
        if (await db.GroupMembers.AnyAsync(member => member.GroupId == groupId && member.UserId == user, ct)) return true;

        db.Add(new GroupMember(groupId, user));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 }
            && !ct.IsCancellationRequested)
        {
            if (!await db.GroupMembers.AnyAsync(member => member.GroupId == groupId && member.UserId == user, ct)) throw;
        }
        return true;
    }
}
