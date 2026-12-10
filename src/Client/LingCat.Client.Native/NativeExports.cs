using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

namespace LingCat.Client.Native;

public static class NativeExports
{
#if LINGCAT_ANDROID
    [DllImport("System.Security.Cryptography.Native.Android")]
    private static extern int AndroidCryptoNative_InitLibraryOnLoad(nint vm, nint reserved);

    [UnmanagedCallersOnly(EntryPoint = "JNI_OnLoad")]
    public static int OnLoad(nint vm, nint reserved) => AndroidCryptoNative_InitLibraryOnLoad(vm, reserved);
#endif

    [UnmanagedCallersOnly(EntryPoint = "Java_io_github_moonleeeaf_lingcat_prototype_NativeBridge_abiVersion")]
    public static int AbiVersion(nint env, nint type) => 1;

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
            var addressBytes = JniByteArray.Read(env, address, 2048);
            var keyBytes = JniByteArray.Read(env, key, 32);
            if (addressBytes is null || keyBytes?.Length != 32
                || !Uri.TryCreate(Encoding.UTF8.GetString(addressBytes), UriKind.Absolute, out var uri))
                return 1;

            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var connection = ServerDiscovery.ConnectAsync(http, uri, keyBytes,
                ct: timeout.Token).GetAwaiter().GetResult();
            connection.Session.Dispose();
            return 0;
        }
        catch (ArgumentException) { return 1; }
        catch (Exception) { return 3; }
    }
}
