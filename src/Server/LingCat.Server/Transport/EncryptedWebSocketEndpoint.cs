using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading.Channels;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

namespace LingCat.Server.Transport;

internal sealed class EncryptedWebSocketEndpoint(IConfiguration configuration, ConfiguredAccounts accounts,
    RealtimeConnections connections, IHostApplicationLifetime lifetime, ILogger<EncryptedWebSocketEndpoint> logger)
{
    private readonly SemaphoreSlim _slots = new(128, 128);

    public async Task RunAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!_slots.Wait(0))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
            try
            {
                stop.CancelAfter(TimeSpan.FromSeconds(10));
                using var transport = await HandshakeAsync(socket, stop.Token);
                var record = await WebSocketNoiseProtocol.ReceiveAsync(socket, HttpNoiseProtocol.MaxRecordSize, stop.Token);
                if (record is null) return;

                var request = HttpNoiseProtocol.Decrypt(transport, record, PackageRequest.Parser);
                var response = new PackageResponse { RequestId = request.RequestId };
                if (!Guid.TryParseExact(request.RequestId, "N", out _) || request.UserLogin is not { } login)
                    response.Error = new ErrorResponse { Code = RpcError.InvalidRequest };
                else if (!Guid.TryParseExact(login.UserId, "D", out var id) || !accounts.Verify(id, login.LoginKey.Span))
                    response.Error = new ErrorResponse { Code = RpcError.Unauthenticated };
                else
                    response.UserLogin = new UserLoginResponse { UserId = id.ToString("D") };

                ChannelReader<PackageEvent>? events = null;
                using var subscription = response.UserLogin is { } user
                    ? connections.Subscribe(Guid.Parse(user.UserId), out events) : null;
                if (response.UserLogin is not null && subscription is null)
                    response.Error = new ErrorResponse { Code = RpcError.Busy };

                await WebSocketNoiseProtocol.SendAsync(socket, HttpNoiseProtocol.Encrypt(transport, response), stop.Token);
                if (subscription is null) return;

                stop.CancelAfter(TimeSpan.FromMinutes(30));
                var send = SendEventsAsync(socket, transport, events!, stop.Token);
                var receive = WatchForCloseAsync(socket, stop.Token);
                await Task.WhenAny(send, receive);
                await stop.CancelAsync();
                await Task.WhenAll(send, receive);
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException
                or CryptographicException or InvalidProtocolBufferException or ChannelClosedException or InvalidDataException)
            {
                logger.LogDebug("WebSocket session {TraceId} ended: {ErrorType}", context.TraceIdentifier, ex.GetType().Name);
            }
            finally
            {
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeTimeout.Token); }
                    catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
                }
            }
        }
        finally { _slots.Release(); }
    }

    private async Task<Noise.Transport> HandshakeAsync(WebSocket socket, CancellationToken ct)
    {
        var initial = await WebSocketNoiseProtocol.ReceiveAsync(socket, WebSocketNoiseProtocol.HandshakeSize, ct);
        if (initial?.Length != WebSocketNoiseProtocol.HandshakeSize) throw new InvalidDataException("Invalid handshake.");
        HttpNoiseProtocol.ValidatePublicKey(initial.AsSpan(0, 32));
        var key = ConfiguredAccounts.ReadKey(configuration["Transport:PrivateKey"], "Transport:PrivateKey");
        try
        {
            using var handshake = WebSocketNoiseProtocol.Respond(key);
            handshake.ReadMessage(initial, []);
            var reply = new byte[WebSocketNoiseProtocol.HandshakeSize];
            var (_, _, transport) = handshake.WriteMessage([], reply);
            try
            {
                await WebSocketNoiseProtocol.SendAsync(socket, reply, ct);
                return transport;
            }
            catch { transport.Dispose(); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static async Task SendEventsAsync(WebSocket socket, Noise.Transport transport,
        ChannelReader<PackageEvent> queue, CancellationToken ct)
    {
        await foreach (var packet in queue.ReadAllAsync(ct))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await WebSocketNoiseProtocol.SendAsync(socket, HttpNoiseProtocol.Encrypt(transport, packet), timeout.Token);
        }
    }

    private static async Task WatchForCloseAsync(WebSocket socket, CancellationToken ct)
    {
        if (await WebSocketNoiseProtocol.ReceiveAsync(socket, 0, ct) is not null)
            throw new InvalidDataException("Unexpected WebSocket request after login.");
    }
}
