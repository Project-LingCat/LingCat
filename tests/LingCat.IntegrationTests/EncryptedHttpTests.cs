using System.Net;
using System.Security.Cryptography;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LingCat.IntegrationTests;

public sealed class EncryptedHttpTests : IAsyncLifetime
{
    private readonly Noise.KeyPair _serverKey = Noise.KeyPair.Generate();
    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _otherUser = Guid.NewGuid();
    private readonly byte[] _loginKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _otherLoginKey = RandomNumberGenerator.GetBytes(32);
    private readonly SqliteConnection _anchor = new($"Data Source=lingcat-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False;Foreign Keys=True");
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        await _anchor.OpenAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Transport:PrivateKey"] = Convert.ToBase64String(_serverKey.PrivateKey),
                [$"Transport:Accounts:{_user:D}"] = Convert.ToBase64String(SHA256.HashData(_loginKey)),
                [$"Transport:Accounts:{_otherUser:D}"] = Convert.ToBase64String(SHA256.HashData(_otherLoginKey)),
                ["ConnectionStrings:LingCat"] = _anchor.ConnectionString
            }));
        });
        _factory.UseKestrel(0);
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _anchor.DisposeAsync();
        _serverKey.Dispose();
        CryptographicOperations.ZeroMemory(_loginKey);
        CryptographicOperations.ZeroMemory(_otherLoginKey);
    }

    [Fact]
    public async Task Plain_http_carries_encrypted_login_and_self_chat()
    {
        using var http = CreateClient();
        Assert.Equal("http", http.BaseAddress!.Scheme);
        using var session = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var create = new PackageRequest
        {
            GetOrCreateDirectChat = new GetOrCreateDirectChatRequest { PeerUserId = _user.ToString("D") }
        };
        Assert.Equal(RpcError.Unauthenticated, (await session.SendAsync(create)).Error.Code);
        Assert.Equal(RpcError.Unauthenticated, (await session.SendAsync(Login(_user, _otherLoginKey))).Error.Code);
        Assert.Equal(_user.ToString("D"), (await session.SendAsync(Login(_user, _loginKey))).UserLogin.UserId);

        var chat = (await session.SendAsync(create)).GetOrCreateDirectChat.Chat;
        Assert.Equal(_user.ToString("D"), chat.UserAId);
        Assert.Equal(chat.UserAId, chat.UserBId);
        Assert.Equal(chat.ChatId, (await session.SendAsync(create)).GetOrCreateDirectChat.Chat.ChatId);
        var query = new PackageRequest { QueryChatInfo = new QueryChatInfoRequest { ChatId = chat.ChatId } };
        Assert.Equal(chat, (await session.SendAsync(query)).QueryChatInfo.Chat);

        using var otherSession = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        Assert.Equal(_otherUser.ToString("D"), (await otherSession.SendAsync(Login(_otherUser, _otherLoginKey))).UserLogin.UserId);
        Assert.Equal(RpcError.NotFound, (await otherSession.SendAsync(query)).Error.Code);
    }

    [Fact]
    public async Task Incorrect_server_pin_is_rejected()
    {
        using var http = CreateClient();
        using var otherKey = Noise.KeyPair.Generate();
        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => EncryptedHttpSession.ConnectAsync(http, otherKey.PublicKey));
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalid_or_repeated_record_closes_session(bool replay)
    {
        using var http = CreateClient();
        using var handshake = HttpNoiseProtocol.Initiate(_serverKey.PublicKey);
        var initial = new byte[HttpNoiseProtocol.InitialSize];
        handshake.WriteMessage([], initial);
        using var hello = await PostAsync(http, "api/v1/session", initial);
        hello.EnsureSuccessStatusCode();
        var id = new byte[HttpNoiseProtocol.SessionIdSize];
        var (_, _, transport) = handshake.ReadMessage(await hello.Content.ReadAsByteArrayAsync(), id);
        using (transport)
        {
            var request = Login(_user, _loginKey);
            request.RequestId = Guid.NewGuid().ToString("N");
            var record = HttpNoiseProtocol.Encrypt(transport, request);
            var idHex = Convert.ToHexString(id);
            if (replay)
            {
                using var accepted = await PostAsync(http, "api/v1/rpc", record, idHex);
                accepted.EnsureSuccessStatusCode();
            }
            else
            {
                record[^1] ^= 1;
            }

            using var rejected = await PostAsync(http, "api/v1/rpc", record, idHex);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var again = await PostAsync(http, "api/v1/rpc", record, idHex);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }
    }

    private HttpClient CreateClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri(_factory.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single()),
        AllowAutoRedirect = false
    });

    private static PackageRequest Login(Guid user, byte[] key) => new()
    {
        UserLogin = new UserLoginRequest { UserId = user.ToString("D"), LoginKey = ByteString.CopyFrom(key) }
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, byte[] body, string? id = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new(HttpNoiseProtocol.MediaType);
        if (id is not null) request.Headers.Add(HttpNoiseProtocol.SessionHeader, id);
        return await http.SendAsync(request);
    }
}
