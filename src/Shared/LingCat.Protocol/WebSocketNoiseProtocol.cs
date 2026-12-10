using System.Net.WebSockets;

using Noise;

namespace LingCat.Protocol;

public static class WebSocketNoiseProtocol
{
    public const string Path = "/ws/v1";
    public const int HandshakeSize = HttpNoiseProtocol.InitialSize;

    public static HandshakeState Initiate(byte[] key) => HttpNoiseProtocol.Initiate(key, "LingCat/ws-events/v1"u8);
    public static HandshakeState Respond(byte[] key) => HttpNoiseProtocol.Respond(key, "LingCat/ws-events/v1"u8);

    public static async Task<byte[]?> ReceiveAsync(WebSocket socket, int limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[limit + 1];
        int length = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            length += result.Count;
            if (result.MessageType != WebSocketMessageType.Binary || length > limit)
                throw new InvalidDataException("Invalid binary WebSocket record.");
            if (result.EndOfMessage) return buffer[..length];
        }
    }

    public static ValueTask SendAsync(WebSocket socket, byte[] record, CancellationToken cancellationToken) =>
        socket.SendAsync(record.AsMemory(), WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);
}
