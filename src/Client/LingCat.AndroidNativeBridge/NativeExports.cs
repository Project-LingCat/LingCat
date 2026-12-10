using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

namespace LingCat.AndroidNativeBridge;

public static class NativeExports
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private static readonly ConcurrentDictionary<long, EncryptedHttpSession> Sessions = new();
    private static readonly ConcurrentDictionary<long, EncryptedWebSocketSession> EventSessions = new();
    private static long _nextHandle;

#if LINGCAT_ANDROID
    [DllImport("System.Security.Cryptography.Native.Android")]
    private static extern int AndroidCryptoNative_InitLibraryOnLoad(nint vm, nint reserved);

    [UnmanagedCallersOnly(EntryPoint = "JNI_OnLoad")]
    public static int OnLoad(nint vm, nint reserved) => AndroidCryptoNative_InitLibraryOnLoad(vm, reserved);
#endif

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_abiVersion")]
    public static int AbiVersion(nint env, nint type) => 3;

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_probe")]
    public static int Probe(nint env, nint type, nint input)
    {
        try
        {
            var data = JniByteArray.Read(env, input, 4096);
            if (data is null) return 1;
            var packet = PackageRequest.Parser.ParseFrom(data);
            if (packet.GetMyChats?.Limit != 1) return 1;

            using var keys = Noise.KeyPair.Generate();
            return CryptographicOperations.FixedTimeEquals(keys.PublicKey, HttpNoiseProtocol.DerivePublicKey(keys.PrivateKey)) ? 0 : 2;
        }
        catch (InvalidProtocolBufferException) { return 1; }
        catch (Exception) { return 2; }
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_checkServer")]
    public static int CheckServer(nint env, nint type, nint address, nint key)
    {
        try
        {
            using var session = Connect(env, address, key);
            return 0;
        }
        catch (ArgumentException) { return 1; }
        catch (Exception) { return 3; }
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_openHttpSession")]
    public static long OpenHttpSession(nint env, nint type, nint address, nint key)
    {
        EncryptedHttpSession? session = null;
        try
        {
            session = Connect(env, address, key);
            var handle = Interlocked.Increment(ref _nextHandle);
            if (handle <= 0 || !Sessions.TryAdd(handle, session)) return -3;
            session = null;
            return handle;
        }
        catch (ArgumentException) { return -1; }
        catch (Exception) { return -3; }
        finally { session?.Dispose(); }
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_sendHttpRequest")]
    public static nint SendHttpRequest(nint env, nint type, long handle, nint request)
    {
        try
        {
            if (!Sessions.TryGetValue(handle, out var session)) return 0;
            var data = JniByteArray.Read(env, request, HttpNoiseProtocol.MaxRecordSize - HttpNoiseProtocol.TagSize);
            if (data is null) return 0;
            PackageRequest packet;
            try { packet = PackageRequest.Parser.ParseFrom(data); }
            catch (InvalidProtocolBufferException) { return 0; }
            finally { CryptographicOperations.ZeroMemory(data); }
            if (packet.OperationCase == PackageRequest.OperationOneofCase.None) return 0;
            return JniByteArray.Write(env, session.SendAsync(packet).GetAwaiter().GetResult().ToByteArray());
        }
        catch (Exception)
        {
            Close(handle);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_closeHttpSession")]
    public static void CloseHttpSession(nint env, nint type, long handle) => Close(handle);

    private static void Close(long handle)
    {
        if (Sessions.TryRemove(handle, out var session)) session.Dispose();
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_openWebSocketSession")]
    public static long OpenWebSocketSession(nint env, nint type, nint address, nint key, nint credentials)
    {
        EncryptedWebSocketSession? session = null;
        try
        {
            if (!ReadServer(env, address, key, out var uri, out var pin)) return -1;
            var data = JniByteArray.Read(env, credentials, 256);
            if (data is null) return -1;
            UserLoginRequest login;
            try { login = UserLoginRequest.Parser.ParseFrom(data); }
            catch (InvalidProtocolBufferException) { return -1; }
            finally { CryptographicOperations.ZeroMemory(data); }
            if (!Guid.TryParseExact(login.UserId, "D", out var id) || id == Guid.Empty || login.LoginKey.Length != 32)
                return -1;

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var identity = ServerDiscovery.DiscoverAsync(Http, uri!, timeout.Token).GetAwaiter().GetResult();
                if (!CryptographicOperations.FixedTimeEquals(identity.GetPublicKey(), pin!)) return -2;
                session = EncryptedWebSocketSession.ConnectAsync(identity.WebSocketAddress, pin!, login, timeout.Token)
                    .GetAwaiter().GetResult();
            }
            finally { login.LoginKey = ByteString.Empty; }

            var handle = Interlocked.Increment(ref _nextHandle);
            if (handle <= 0 || !EventSessions.TryAdd(handle, session)) return -3;
            session = null;
            return handle;
        }
        catch (ArgumentException) { return -1; }
        catch (OperationCanceledException) { return -4; }
        catch (Exception) { return -3; }
        finally { session?.Dispose(); }
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_receiveEvent")]
    public static nint ReceiveEvent(nint env, nint type, long handle)
    {
        try
        {
            if (!EventSessions.TryGetValue(handle, out var session)) return 0;
            var packet = session.ReceiveAsync().GetAwaiter().GetResult();
            if (packet is not null) return JniByteArray.Write(env, packet.ToByteArray());
        }
        catch (Exception) { }
        CloseEvents(handle);
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_closeWebSocketSession")]
    public static void CloseWebSocketSession(nint env, nint type, long handle) => CloseEvents(handle);

    private static void CloseEvents(long handle)
    {
        if (EventSessions.TryRemove(handle, out var session)) session.Dispose();
    }

    private static EncryptedHttpSession Connect(nint env, nint address, nint key)
    {
        if (!ReadServer(env, address, key, out var uri, out var keyBytes))
            throw new ArgumentException("Expected a server URL and a 32-byte Noise public key.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return ServerDiscovery.ConnectAsync(Http, uri!, keyBytes!, ct: timeout.Token).GetAwaiter().GetResult().Session;
    }

    private static bool ReadServer(nint env, nint address, nint key, out Uri? uri, out byte[]? pin)
    {
        var bytes = JniByteArray.Read(env, address, 2048);
        pin = JniByteArray.Read(env, key, 32);
        uri = null;
        return bytes is not null && pin?.Length == 32
            && Uri.TryCreate(Encoding.UTF8.GetString(bytes), UriKind.Absolute, out uri)
            && uri.Scheme is "http" or "https";
    }
}
