using System.Security.Cryptography;

namespace LingCat.Server.Transport;

internal sealed class ConfiguredAccounts
{
    private readonly Dictionary<Guid, byte[]> _hashes = new();

    public ConfiguredAccounts(IConfiguration configuration)
    {
        foreach (var account in configuration.GetSection("Transport:Accounts").GetChildren())
        {
            if (!Guid.TryParseExact(account.Key, "D", out var id) || id == Guid.Empty)
            {
                throw new InvalidOperationException("Transport:Accounts must be keyed by non-empty user GUIDs.");
            }

            _hashes.Add(id, ReadKey(account.Value, "Transport account key hash"));
        }
    }

    public bool Contains(Guid userId) => _hashes.ContainsKey(userId);

    public bool Verify(Guid userId, ReadOnlySpan<byte> key) => key.Length == 32
        && _hashes.TryGetValue(userId, out var hash)
        && CryptographicOperations.FixedTimeEquals(hash, SHA256.HashData(key));

    internal static byte[] ReadKey(string? value, string name)
    {
        var key = new byte[32];
        if (value is null || !Convert.TryFromBase64String(value, key, out int length) || length != key.Length)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException($"{name} must contain 32 bytes encoded as Base64.");
        }

        return key;
    }
}
