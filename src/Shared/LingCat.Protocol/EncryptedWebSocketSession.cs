using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;

using LingCat.Protocol.V1;

namespace LingCat.Protocol;

public sealed class EncryptedWebSocketSession : IDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly Noise.Transport _transport;
    private readonly Lock _gate = new();
    private bool _receiving;
    private bool _disposed;

    private EncryptedWebSocketSession(ClientWebSocket socket, Noise.Transport transport)
    {
        _socket = socket;
        _transport = transport;
    }

    public static async Task<EncryptedWebSocketSession> ConnectAsync(Uri endpoint, byte[] pinnedPublicKey,
        UserLoginRequest login, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var socket = new ClientWebSocket();
        Noise.Transport? transport = null;
        try
        {
            using var handshake = WebSocketNoiseProtocol.Initiate(pinnedPublicKey);
            var initial = new byte[WebSocketNoiseProtocol.HandshakeSize];
            handshake.WriteMessage([], initial);
            await socket.ConnectAsync(endpoint, ct);
            await WebSocketNoiseProtocol.SendAsync(socket, initial, ct);
            var reply = await WebSocketNoiseProtocol.ReceiveAsync(socket, WebSocketNoiseProtocol.HandshakeSize, ct);
            if (reply is null) throw new EndOfStreamException("WebSocket closed during handshake.");
            if (reply.Length != WebSocketNoiseProtocol.HandshakeSize) throw new CryptographicException("Noise handshake failed.");
            HttpNoiseProtocol.ValidatePublicKey(reply.AsSpan(0, 32));
            (_, _, transport) = handshake.ReadMessage(reply, []);

            var request = new PackageRequest { RequestId = Guid.NewGuid().ToString("N"), UserLogin = login };
            await WebSocketNoiseProtocol.SendAsync(socket, HttpNoiseProtocol.Encrypt(transport, request), ct);
            var record = await WebSocketNoiseProtocol.ReceiveAsync(socket, HttpNoiseProtocol.MaxRecordSize, ct);
            if (record is null) throw new EndOfStreamException("WebSocket closed during login.");
            var result = HttpNoiseProtocol.Decrypt(transport, record, PackageResponse.Parser);
            if (result.RequestId == request.RequestId && result.Error?.Code == RpcError.Busy)
                throw new IOException("WebSocket server is busy.");
            if (result.RequestId != request.RequestId || result.UserLogin is not { } user
                || !Guid.TryParse(user.UserId, out var authenticated) || !Guid.TryParse(login.UserId, out var requested)
                || authenticated != requested)
                throw new AuthenticationException("WebSocket login was not accepted.");

            return new EncryptedWebSocketSession(socket, transport);
        }
        catch
        {
            transport?.Dispose();
            socket.Dispose();
            throw;
        }
    }

    public async Task<PackageEvent?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_receiving) throw new InvalidOperationException("Only one event receive may be active.");
            _receiving = true;
        }

        try
        {
            var record = await WebSocketNoiseProtocol.ReceiveAsync(_socket, HttpNoiseProtocol.MaxRecordSize, cancellationToken);
            if (record is null)
            {
                Dispose();
                return null;
            }
            return HttpNoiseProtocol.Decrypt(_transport, record, PackageEvent.Parser);
        }
        catch { Dispose(); throw; }
        finally
        {
            lock (_gate)
            {
                _receiving = false;
                if (_disposed) _transport.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _socket.Dispose();
            if (!_receiving) _transport.Dispose();
        }
    }
}
