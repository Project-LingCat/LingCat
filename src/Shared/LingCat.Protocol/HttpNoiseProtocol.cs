using System.Runtime.InteropServices;
using System.Security.Cryptography;

using Google.Protobuf;

using Noise;

namespace LingCat.Protocol;

public static class HttpNoiseProtocol
{
    public const string MediaType = "application/octet-stream";
    public const string SessionHeader = "LingCat-Session";
    public const int TagSize = 16;
    public const int SessionIdSize = 32;
    public const int InitialSize = 32 + TagSize;
    public const int HandshakeResponseSize = InitialSize + SessionIdSize;
    public const int MaxRecordSize = 16 * 1024;

    private static readonly Noise.Protocol Protocol = new(HandshakePattern.NK,
        CipherFunction.ChaChaPoly, HashFunction.Sha256);

    public static HandshakeState Initiate(byte[] pinnedPublicKey) => Initiate(pinnedPublicKey, "LingCat/http-rpc/v1"u8);

    internal static HandshakeState Initiate(byte[] pinnedPublicKey, ReadOnlySpan<byte> prologue)
    {
        ValidatePublicKey(pinnedPublicKey);
        return Protocol.Create(initiator: true, prologue: prologue.ToArray(), rs: pinnedPublicKey);
    }

    public static HandshakeState Respond(byte[] privateKey) =>
        Respond(privateKey, "LingCat/http-rpc/v1"u8);

    internal static HandshakeState Respond(byte[] privateKey, ReadOnlySpan<byte> prologue) =>
        Protocol.Create(initiator: false, prologue: prologue.ToArray(), s: privateKey);

    public static void ValidatePublicKey(ReadOnlySpan<byte> publicKey)
    {
        // Noise.NET 1.0.0 ignores libsodium's X25519 failure status. Check peer keys
        // explicitly before handing them to Noise. This scalar is public, only for validation.
        Span<byte> check = stackalloc byte[32];
        Span<byte> scalar = stackalloc byte[32];
        scalar.Clear();
        if (publicKey.Length != 32 || ValidateX25519(ref check[0], ref scalar[0],
            in MemoryMarshal.GetReference(publicKey)) != 0)
        {
            throw new CryptographicException("Invalid Noise public key.");
        }
    }

    [DllImport("libsodium", EntryPoint = "crypto_scalarmult_curve25519", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ValidateX25519(ref byte output, ref byte scalar, in byte publicKey);

    public static byte[] DerivePublicKey(ReadOnlySpan<byte> privateKey)
    {
        if (privateKey.Length != 32) throw new ArgumentException("Expected a 32-byte private key.", nameof(privateKey));
        var publicKey = new byte[32];
        if (DeriveX25519(ref publicKey[0], in MemoryMarshal.GetReference(privateKey)) != 0)
            throw new CryptographicException("Could not derive the Noise public key.");
        return publicKey;
    }

    [DllImport("libsodium", EntryPoint = "crypto_scalarmult_curve25519_base", CallingConvention = CallingConvention.Cdecl)]
    private static extern int DeriveX25519(ref byte output, in byte scalar);

    public static byte[] Encrypt(Transport transport, IMessage message)
    {
        if (message.CalculateSize() > MaxRecordSize - TagSize)
        {
            throw new InvalidDataException("RPC payload is too large.");
        }

        var plaintext = message.ToByteArray();
        try
        {
            var record = new byte[plaintext.Length + TagSize];
            transport.WriteMessage(plaintext, record);
            return record;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static T Decrypt<T>(Transport transport, byte[] record, MessageParser<T> parser) where T : IMessage<T>
    {
        if (record.Length is < TagSize or > MaxRecordSize)
        {
            throw new InvalidDataException("Invalid RPC record size.");
        }

        var plaintext = new byte[record.Length - TagSize];
        try
        {
            return parser.ParseFrom(plaintext, 0, transport.ReadMessage(record, plaintext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[limit + 1];
        int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        return length <= limit ? buffer[..length] : throw new InvalidDataException("HTTP body is too large.");
    }
}
