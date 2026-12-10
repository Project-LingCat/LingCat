using System.Globalization;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

if (args is [] or ["--help"] or ["-h"])
{
    PrintUsage(Console.Out);
    return 0;
}

if (args.Length < 3 || !Uri.TryCreate(args[0], UriKind.Absolute, out var address)
    || address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0
    || address.Query.Length != 0 || address.Fragment.Length != 0
    || !Guid.TryParse(args[1], out var userId) || userId == Guid.Empty)
{
    PrintUsage(Console.Error);
    return 2;
}

var command = args[2..];
var requests = BuildRequests(command, userId);
if (requests is null)
{
    PrintUsage(Console.Error);
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, signal) => { signal.Cancel = true; stop.Cancel(); };
var ct = stop.Token;
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
try
{
    var pinPath = PinPath(address);
    var hasStoredPin = File.Exists(pinPath);
    var pin = hasStoredPin ? Convert.FromBase64String(await File.ReadAllTextAsync(pinPath, ct)) : null;
    if (Environment.GetEnvironmentVariable("LINGCAT_SERVER_PUBLIC_KEY") is { } configuredKey)
    {
        var trustedKey = Convert.FromBase64String(configuredKey);
        if (pin is not null && !CryptographicOperations.FixedTimeEquals(pin, trustedKey))
            throw new AuthenticationException("The configured public key does not match the saved key.");
        pin = trustedKey;
    }
    var (session, identity) = await ServerDiscovery.ConnectAsync(http, address, pin, ConfirmAsync, ct);
    using (session)
    {
        if (!hasStoredPin) await SavePinAsync(pinPath, identity, ct);
        var login = new UserLoginRequest { UserId = userId.ToString("D"), LoginKey = ReadLoginKey() };
        try
        {
            Check(await session.SendAsync(new PackageRequest { UserLogin = login }, ct));
            await requests(session, identity, login, ct);
        }
        finally { login.LoginKey = ByteString.Empty; }
    }
    return 0;
}
catch (OperationCanceledException) when (ct.IsCancellationRequested) { return 0; }
catch (Exception ex) when (ex is HttpRequestException or IOException or AuthenticationException or CryptographicException
    or ArgumentException or System.Net.WebSockets.WebSocketException or JsonException or InvalidProtocolBufferException
    or UnauthorizedAccessException or FormatException or OperationCanceledException)
{
    Console.Error.WriteLine($"LingCat: {ex.Message}");
    return 1;
}

static Func<EncryptedHttpSession, ServerIdentity, UserLoginRequest, CancellationToken, Task>? BuildRequests(string[] args, Guid user)
{
    switch (args)
    {
        case ["chats"]:
            return (session, _, _, ct) => ListChatsAsync(session, ct);
        case ["watch"]:
            return WatchAsync;
        case ["direct", var peer] when peer == "self" || IsId(peer):
            return async (session, _, _, ct) => WriteJson(Check(await session.SendAsync(new PackageRequest
            {
                GetOrCreateDirectChat = new() { PeerUserId = peer == "self" ? user.ToString("D") : Guid.Parse(peer).ToString("D") }
            }, ct)).GetOrCreateDirectChat.Chat);
        case ["send", var chat, var text, ..] when IsId(chat) && !string.IsNullOrWhiteSpace(text)
            && (args.Length == 3 || args.Length == 4 && IsId(args[3])):
            var clientId = args.Length == 4 ? Guid.Parse(args[3]) : Guid.NewGuid();
            return async (session, _, _, ct) =>
            {
                Console.Error.WriteLine($"client_message_id: {clientId:D}");
                WriteJson(Check(await session.SendAsync(new PackageRequest
                {
                    SendChatMessage = new() { ChatId = Guid.Parse(chat).ToString("D"), ClientMessageId = clientId.ToString("D"), Text = text }
                }, ct)).SendChatMessage.Message);
            };
        case ["history", var chat, ..] when IsId(chat) && (args.Length == 2 || args.Length == 3
            && long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out _)):
            long after = args.Length == 3 ? long.Parse(args[2], CultureInfo.InvariantCulture) : 0;
            return (session, _, _, ct) => ReadHistoryAsync(session, Guid.Parse(chat).ToString("D"), after, ct);
        default:
            return null;
    }
}

static bool IsId(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty;

static async Task ListChatsAsync(EncryptedHttpSession session, CancellationToken ct)
{
    string cursor = "";
    do
    {
        var page = Check(await session.SendAsync(new PackageRequest
        {
            GetMyChats = new() { AfterChatId = cursor }
        }, ct)).GetMyChats;
        foreach (var chat in page.Chats) WriteJson(chat);
        cursor = page.NextAfterChatId;
    } while (cursor.Length != 0);
}

static async Task ReadHistoryAsync(EncryptedHttpSession session, string chatId, long after, CancellationToken ct)
{
    bool more;
    do
    {
        var page = Check(await session.SendAsync(new PackageRequest
        {
            GetChatMessages = new() { ChatId = chatId, AfterSequence = after }
        }, ct)).GetChatMessages;
        foreach (var message in page.Messages) WriteJson(message);
        after = page.NextAfterSequence;
        more = page.HasMore;
    } while (more);
}

static async Task WatchAsync(EncryptedHttpSession _, ServerIdentity identity, UserLoginRequest login, CancellationToken ct)
{
    using var events = await EncryptedWebSocketSession.ConnectAsync(identity.WebSocketAddress, identity.GetPublicKey(), login, ct);
    Console.Error.WriteLine("已订阅实时事件，按 Ctrl+C 退出。");
    while (await events.ReceiveAsync(ct) is { } packet) WriteJson(packet);
    Console.Error.WriteLine("实时连接已关闭；重连后可用 chats 和 history 补拉。");
}

static PackageResponse Check(PackageResponse response) => response.Error is { } error
    ? throw new IOException($"RPC failed: {error.Code}.") : response;

// Encode before printing so remote text can't emit terminal control sequences.
static void WriteJson(IMessage message)
{
    using var json = JsonDocument.Parse(JsonFormatter.Default.Format(message));
    Console.WriteLine(JsonSerializer.Serialize(json.RootElement, CliJsonContext.Default.JsonElement));
}

static Task<bool> ConfirmAsync(ServerIdentity identity, CancellationToken _)
{
    Console.Error.WriteLine($"首次连接：{identity.BaseAddress}\nNoise 公钥 SHA-256：{identity.Fingerprint}");
    if (Console.IsInputRedirected) return Task.FromResult(false);
    Console.Error.Write("核对指纹后，输入 yes 接受并保存公钥：");
    return Task.FromResult(Console.ReadLine() == "yes");
}

static string PinPath(Uri address)
{
    var config = Environment.GetEnvironmentVariable("LINGCAT_CLI_CONFIG_DIR");
    if (string.IsNullOrWhiteSpace(config))
        config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LingCat", "Cli");
    var path = ServerDiscovery.ValidateBasePath(address.AbsolutePath);
    var normalized = new UriBuilder(address) { Path = path }.Uri.AbsoluteUri;
    var file = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))) + ".pin";
    return Path.Combine(config, file);
}

static async Task SavePinAsync(string path, ServerIdentity identity, CancellationToken ct)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var temp = path + "." + Guid.NewGuid().ToString("N");
    try
    {
        await File.WriteAllTextAsync(temp, identity.PublicKey, ct);
        try { File.Move(temp, path); }
        catch (IOException) when (File.Exists(path))
        {
            if (!string.Equals((await File.ReadAllTextAsync(path, ct)).Trim(), identity.PublicKey, StringComparison.Ordinal))
                throw new AuthenticationException("A different public key was saved for this server.");
        }
    }
    finally { File.Delete(temp); }
}

static ByteString ReadLoginKey()
{
    var input = Environment.GetEnvironmentVariable("LINGCAT_LOGIN_KEY");
    if (input is null)
    {
        if (Console.IsInputRedirected) throw new AuthenticationException("Set LINGCAT_LOGIN_KEY for non-interactive login.");
        Console.Error.Write("登录 Key（输入不回显）：");
        var typed = new StringBuilder();
        while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace && typed.Length > 0) typed.Length--;
            else if (!char.IsControl(key.KeyChar) && typed.Length < 128) typed.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        input = typed.ToString();
    }
    Span<byte> secret = stackalloc byte[32];
    try
    {
        if (!Convert.TryFromBase64String(input, secret, out var length) || length != secret.Length)
            throw new AuthenticationException("The login key must be 32 bytes encoded as Base64.");
        return ByteString.CopyFrom(secret);
    }
    finally { CryptographicOperations.ZeroMemory(secret); }
}

static void PrintUsage(TextWriter writer) => writer.WriteLine("""
    用法：lingcat <http(s)://服务器[/子路径/]> <用户 UUID> <命令>
      chats                                 列出会话
      direct <self|对方 UUID>                创建或获取私聊
      send <会话 UUID> <正文> [客户端消息 UUID] 发送文本消息
      history <会话 UUID> [起始序号]          按序号读取历史
      watch                                 接收实时事件
    """);

[JsonSerializable(typeof(JsonElement))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
