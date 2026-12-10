using System.Security.Cryptography;

using LingCat.Infrastructure.Persistence;
using LingCat.Modules.Chat.Application;
using LingCat.Modules.Groups.Application;
using LingCat.Modules.Media.Application;
using LingCat.Modules.Messaging.Application;
using LingCat.Protocol;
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
builder.Services.AddSingleton<RealtimeConnections>();
builder.Services.AddSingleton<EncryptedWebSocketEndpoint>();
builder.Services.AddDbContextFactory<LingCatDbContext>(options => options.UseSqlite(
    builder.Configuration.GetConnectionString("LingCat") ?? "Data Source=lingcat.db;Foreign Keys=True"));
builder.Services.AddSingleton<IDirectChatStore, SqliteDirectChatStore>();
builder.Services.AddSingleton<IMyChatQuery, SqliteMyChatQuery>();
builder.Services.AddSingleton<IGroupStore, SqliteGroupStore>();
builder.Services.AddSingleton<IChatMessageStore, SqliteChatMessageStore>();
builder.Services.AddSingleton<IMediaService>(services => new LocalMediaService(
    services.GetRequiredService<IDbContextFactory<LingCatDbContext>>(), services.GetRequiredService<TimeProvider>(),
    Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["Media:Root"] ?? "media-data")));

var app = builder.Build();
var publicBasePath = ServerDiscovery.ValidateBasePath(app.Configuration["Transport:BasePath"] ?? "/");
app.Services.GetRequiredService<ConfiguredAccounts>();
await using (var db = await app.Services.GetRequiredService<IDbContextFactory<LingCatDbContext>>().CreateDbContextAsync())
{
    await db.Database.MigrateAsync();
}

if (publicBasePath != "/") app.UsePathBase(publicBasePath.TrimEnd('/'));
app.UseRouting();
app.UseWebSockets();
app.MapServerDiscovery(publicBasePath);
app.MapEncryptedHttp();
app.Map(WebSocketNoiseProtocol.Path, (HttpContext context, EncryptedWebSocketEndpoint endpoint) => endpoint.RunAsync(context));
await app.RunAsync();

public partial class Program;
