using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Messaging.Domain;

using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class LingCatDbContext(DbContextOptions<LingCatDbContext> options) : DbContext(options)
{
    public DbSet<Chat> Chats => Set<Chat>();

    public DbSet<DirectChat> DirectChats => Set<DirectChat>();
    public DbSet<Message> Messages => Set<Message>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LingCatDbContext).Assembly);
        modelBuilder.ConfigureMedia();
    }
}
