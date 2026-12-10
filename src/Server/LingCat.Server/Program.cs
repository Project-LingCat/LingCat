using System.Security.Cryptography;

using LingCat.Infrastructure.Persistence;
using LingCat.Modules.Chat.Application;
using LingCat.Modules.Messaging.Application;
using LingCat.Server.Transport;

using Microsoft.EntityFrameworkCore;

if (args is ["generate-transport-key"])
{
    using var key = Noise.KeyPair.Generate();
    Console.WriteLine($"PrivateKey: {Convert.ToBase64String(key.PrivateKey)}");
    Console.WriteLine($"PublicKey:  {Convert.ToBase64String(key.PublicKey)}");
    return;
}

if (args is ["generate-login-key"])
{
    var key = RandomNumberGenerator.GetBytes(32);
    Console.WriteLine($"UserId:  {Guid.NewGuid():D}");
    Console.WriteLine($"Key:     {Convert.ToBase64String(key)}");
    Console.WriteLine($"KeyHash: {Convert.ToBase64String(SHA256.HashData(key))}");
    CryptographicOperations.ZeroMemory(key);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<HttpSessions>();
builder.Services.AddHostedService(services => services.GetRequiredService<HttpSessions>());
builder.Services.AddSingleton<ConfiguredAccounts>();
builder.Services.AddDbContextFactory<LingCatDbContext>(options => options.UseSqlite(
    builder.Configuration.GetConnectionString("LingCat") ?? "Data Source=lingcat.db;Foreign Keys=True"));
builder.Services.AddSingleton<IDirectChatStore, SqliteDirectChatStore>();
builder.Services.AddSingleton<IChatMessageStore, SqliteChatMessageStore>();

var app = builder.Build();
app.Services.GetRequiredService<ConfiguredAccounts>();
await using (var db = await app.Services.GetRequiredService<IDbContextFactory<LingCatDbContext>>().CreateDbContextAsync())
{
    await db.Database.MigrateAsync();
}

app.MapEncryptedHttp();
await app.RunAsync();

public partial class Program;
