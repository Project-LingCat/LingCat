using LingCat.Infrastructure.Persistence;
using LingCat.Modules.Chat.Domain.Entities;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LingCat.IntegrationTests;

public sealed class DirectChatPersistenceTests : IAsyncLifetime
{
    private readonly SqliteConnection _anchor = new(new SqliteConnectionStringBuilder
    {
        DataSource = $"lingcat-{Guid.NewGuid():N}",
        Mode = SqliteOpenMode.Memory,
        Cache = SqliteCacheMode.Shared,
        Pooling = false,
        ForeignKeys = true
    }.ToString());

    public async Task InitializeAsync()
    {
        await _anchor.OpenAsync();
        await using var db = CreateFactory().CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _anchor.DisposeAsync().AsTask();

    [Fact]
    public async Task Self_chat_is_persisted_and_visible_only_to_its_participant()
    {
        var factory = CreateFactory();
        var store = new SqliteDirectChatStore(factory, TimeProvider.System);
        var userId = Guid.NewGuid();

        var created = await store.GetOrCreateAsync(userId, userId);
        var repeated = await store.GetOrCreateAsync(userId, userId);
        var read = await store.FindForParticipantAsync(created.ChatId, userId);

        Assert.Equal(created.ChatId, repeated.ChatId);
        Assert.NotNull(read);
        Assert.Equal(userId, read.UserAId);
        Assert.Equal(userId, read.UserBId);
        Assert.Equal(ChatType.Direct, read.Chat.Type);
        Assert.Equal(read.Chat.CreatedAt, read.Chat.LastActivityAt);
        Assert.Null(await store.FindForParticipantAsync(created.ChatId, Guid.NewGuid()));
    }

    [Fact]
    public async Task Concurrent_reversed_participants_share_one_chat_without_an_orphan()
    {
        var factory = CreateFactory(new SynchronizeFirstWrites());
        var store = new SqliteDirectChatStore(factory, TimeProvider.System);
        var firstUser = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var secondUser = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var results = await Task.WhenAll(
            store.GetOrCreateAsync(firstUser, secondUser, timeout.Token),
            store.GetOrCreateAsync(secondUser, firstUser, timeout.Token));

        Assert.Equal(results[0].ChatId, results[1].ChatId);
        Assert.Equal(results[0].ChatId, (await store.FindForParticipantAsync(results[0].ChatId, secondUser))?.ChatId);
        await using var db = factory.CreateDbContext();
        Assert.Equal(1, await db.Chats.CountAsync());
        Assert.Equal(1, await db.DirectChats.CountAsync());
    }

    private ContextFactory CreateFactory(params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<LingCatDbContext>()
            .UseSqlite(_anchor.ConnectionString)
            .AddInterceptors(interceptors)
            .Options);

    private sealed class ContextFactory(DbContextOptions<LingCatDbContext> options)
        : IDbContextFactory<LingCatDbContext>
    {
        public LingCatDbContext CreateDbContext() => new(options);
    }

    private sealed class SynchronizeFirstWrites : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            // 两个请求都完成了查询，随后竞争写入同一个用户对。
            if (Interlocked.Increment(ref _arrivals) == 2)
            {
                _ready.SetResult();
            }

            await _ready.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
