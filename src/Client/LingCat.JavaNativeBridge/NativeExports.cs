using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

namespace LingCat.JavaNativeBridge;

public static class NativeExports
{
    private const string Jni = "Java_lingcat_LingCatNativeBridge_";
    private const byte MessageEvent = 1, PeerClosed = 2, TransportError = 3, LocalClosed = 4, ReaderBusy = 5;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private static readonly ConcurrentDictionary<long, EncryptedHttpSession> Sessions = new();
    private static readonly ConcurrentDictionary<long, EventSession> EventSessions = new();
    private sealed class EventSession(EncryptedWebSocketSession socket)
    {
        public EncryptedWebSocketSession Socket { get; } = socket;
        public int Reading;
    }
    private static long _nextHandle;

#if LINGCAT_ANDROID
    [DllImport("System.Security.Cryptography.Native.Android")]
    private static extern int AndroidCryptoNative_InitLibraryOnLoad(nint vm, nint reserved);

    [UnmanagedCallersOnly(EntryPoint = "JNI_OnLoad")]
    public static int OnLoad(nint vm, nint reserved) => AndroidCryptoNative_InitLibraryOnLoad(vm, reserved);
#endif

    [UnmanagedCallersOnly(EntryPoint = Jni + "abiVersion")]
    public static int AbiVersion(nint env, nint type) => 6;

    [UnmanagedCallersOnly(EntryPoint = Jni + "discoverServer")]
    public static nint DiscoverServer(nint env, nint type, nint address)
    {
        try
        {
            var bytes = JniByteArray.Read(env, address, 2048);
            if (bytes is null || !Uri.TryCreate(Encoding.UTF8.GetString(bytes), UriKind.Absolute, out var uri)) return 0;
            var identity = ServerDiscovery.DiscoverAsync(Http, uri).GetAwaiter().GetResult();
            using var output = new MemoryStream();
            using (var json = new Utf8JsonWriter(output))
            {
                json.WriteStartObject();
                json.WriteString("address", identity.BaseAddress.AbsoluteUri);
                json.WriteString("publicKey", identity.PublicKey);
                json.WriteString("fingerprint", identity.Fingerprint);
                json.WriteEndObject();
            }
            return JniByteArray.Write(env, output.ToArray());
        }
        catch (Exception) { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = Jni + "probe")]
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

    [UnmanagedCallersOnly(EntryPoint = Jni + "checkServer")]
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

    [UnmanagedCallersOnly(EntryPoint = Jni + "openHttpSession")]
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

    [UnmanagedCallersOnly(EntryPoint = Jni + "sendHttpRequest")]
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

    [UnmanagedCallersOnly(EntryPoint = Jni + "closeHttpSession")]
    public static void CloseHttpSession(nint env, nint type, long handle) => Close(handle);

    private static void Close(long handle)
    {
        if (Sessions.TryRemove(handle, out var session)) session.Dispose();
    }

    [UnmanagedCallersOnly(EntryPoint = Jni + "openWebSocketSession")]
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
            if (handle <= 0 || !EventSessions.TryAdd(handle, new EventSession(session))) return -3;
            session = null;
            return handle;
        }
        catch (ArgumentException) { return -1; }
        catch (OperationCanceledException) { return -4; }
        catch (AuthenticationException) { return -5; }
        catch (CryptographicException) { return -6; }
        catch (Exception) { return -3; }
        finally { session?.Dispose(); }
    }

    [UnmanagedCallersOnly(EntryPoint = Jni + "receiveEvent")]
    public static nint ReceiveEvent(nint env, nint type, long handle)
    {
        if (!EventSessions.TryGetValue(handle, out var session)) return JniByteArray.Write(env, [LocalClosed]);
        if (Interlocked.Exchange(ref session.Reading, 1) != 0) return JniByteArray.Write(env, [ReaderBusy]);
        byte end = PeerClosed;
        try
        {
            var packet = session.Socket.ReceiveAsync().GetAwaiter().GetResult();
            if (packet is not null)
            {
                var frame = new byte[1 + packet.CalculateSize()];
                frame[0] = MessageEvent;
                packet.WriteTo(frame.AsSpan(1));
                return JniByteArray.Write(env, frame);
            }
        }
        catch (Exception) { end = TransportError; }
        finally { Volatile.Write(ref session.Reading, 0); }
        return JniByteArray.Write(env, [CloseEvents(handle) ? end : LocalClosed]);
    }

    [UnmanagedCallersOnly(EntryPoint = Jni + "closeWebSocketSession")]
    public static void CloseWebSocketSession(nint env, nint type, long handle) => CloseEvents(handle);

    private static bool CloseEvents(long handle)
    {
        if (!EventSessions.TryRemove(handle, out var session)) return false;
        session.Socket.Dispose();
        return true;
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
