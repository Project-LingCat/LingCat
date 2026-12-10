using LingCat.Modules.Chat.Domain.Entities;

using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

public sealed class LingCatDbContext(DbContextOptions<LingCatDbContext> options) : DbContext(options)
{
    public DbSet<Chat> Chats => Set<Chat>();

    public DbSet<DirectChat> DirectChats => Set<DirectChat>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LingCatDbContext).Assembly);
    }
}
