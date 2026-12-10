using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LingCat.Protocol;

public sealed record ServerDiscoveryDocument(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("public_key")] string PublicKey,
    [property: JsonPropertyName("base_path")] string BasePath);

public sealed record ServerIdentity(Uri BaseAddress, string PublicKey, string Fingerprint)
{
    public Uri WebSocketAddress => new UriBuilder(new Uri(BaseAddress, WebSocketNoiseProtocol.Path.TrimStart('/')))
    {
        Scheme = BaseAddress.Scheme == "https" ? "wss" : "ws"
    }.Uri;

    public byte[] GetPublicKey() => Convert.FromBase64String(PublicKey);
}

public static class ServerDiscovery
{
    public const string WellKnownPath = "/.well-known/lingcat";
    public const string DirectPath = "api/v1/discovery";

    public static async Task<ServerIdentity> DiscoverAsync(HttpClient http, Uri address, CancellationToken ct = default)
    {
        var app = NormalizeAddress(address);
        var root = app.AbsolutePath == "/";
        var endpoint = new Uri(app, root ? WellKnownPath : DirectPath);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri != endpoint || response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new InvalidDataException("Expected a LingCat discovery document at the requested address.");

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var document = JsonSerializer.Deserialize(
            await HttpNoiseProtocol.ReadBoundedAsync(stream, 4096, timeout.Token), DiscoveryJsonContext.Default.ServerDiscoveryDocument);
        if (document is not { Version: 1, PublicKey: not null, BasePath: not null })
            throw new InvalidDataException("Unsupported LingCat discovery document.");

        var key = Convert.FromBase64String(document.PublicKey);
        HttpNoiseProtocol.ValidatePublicKey(key);
        if (root) app = new Uri(app, ValidateBasePath(document.BasePath));
        return new(app, Convert.ToBase64String(key), Convert.ToHexString(SHA256.HashData(key)));
    }

    // The caller stores pins per server and supplies a callback only for explicit first-use approval.
    public static async Task<(EncryptedHttpSession Session, ServerIdentity Identity)> ConnectAsync(HttpClient http,
        Uri address, byte[]? pinnedPublicKey, Func<ServerIdentity, CancellationToken, Task<bool>>? approveFirstUse = null,
        CancellationToken ct = default)
    {
        var identity = await DiscoverAsync(http, address, ct);
        var key = identity.GetPublicKey();
        if (pinnedPublicKey is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(pinnedPublicKey, key))
                throw new AuthenticationException("The LingCat server public key has changed.");
        }
        else if (approveFirstUse is null || !await approveFirstUse(identity, ct))
        {
            throw new AuthenticationException("The LingCat server public key was not accepted.");
        }

        var session = await EncryptedHttpSession.ConnectAsync(http, identity.BaseAddress, key, ct);
        return (session, identity);
    }

    public static string ValidateBasePath(string path)
    {
        if (path.Length == 0 || path[0] != '/' || path.Contains("//", StringComparison.Ordinal)
            || path.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '-' or '_' or '.' or '~'))
            || path.Split('/').Any(segment => segment is "." or ".."))
            throw new ArgumentException("Expected a same-origin LingCat base path, such as /lingcat/.", nameof(path));
        return path.EndsWith('/') ? path : path + "/";
    }

    internal static Uri NormalizeAddress(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0
            || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Expected an HTTP(S) LingCat deployment address.", nameof(address));
        return new UriBuilder(address) { Path = ValidateBasePath(address.AbsolutePath) }.Uri;
    }
}

[JsonSerializable(typeof(ServerDiscoveryDocument))]
internal sealed partial class DiscoveryJsonContext : JsonSerializerContext;
