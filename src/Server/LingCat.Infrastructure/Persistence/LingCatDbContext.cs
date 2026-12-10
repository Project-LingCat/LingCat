using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Groups.Domain;
using LingCat.Modules.Messaging.Domain;

using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class LingCatDbContext(DbContextOptions<LingCatDbContext> options) : DbContext(options)
{
    public DbSet<Chat> Chats => Set<Chat>();

    public DbSet<DirectChat> DirectChats => Set<DirectChat>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<Message> Messages => Set<Message>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LingCatDbContext).Assembly);
        modelBuilder.ConfigureMedia();
        modelBuilder.Entity<Group>().ToTable("Groups").HasKey(group => group.Id);
        modelBuilder.Entity<Group>().HasOne<Chat>().WithOne().HasForeignKey<Group>(group => group.ChatId);
        modelBuilder.Entity<GroupMember>().ToTable("GroupMembers").HasKey(member => new { member.GroupId, member.UserId });
        modelBuilder.Entity<GroupMember>().HasIndex(member => new { member.UserId, member.GroupId });
        modelBuilder.Entity<GroupMember>().HasOne<Group>().WithMany().HasForeignKey(member => member.GroupId);
    }
}
