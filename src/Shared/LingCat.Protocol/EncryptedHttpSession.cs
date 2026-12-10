using System.Net.Http.Headers;
using System.Security.Cryptography;

using LingCat.Protocol.V1;

using Noise;

namespace LingCat.Protocol;

public sealed class EncryptedHttpSession : IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _baseAddress;
    private readonly string _sessionId;
    private readonly Transport _transport;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _closed;

    private EncryptedHttpSession(HttpClient http, Uri baseAddress, string sessionId, Transport transport)
    {
        _http = http;
        _baseAddress = baseAddress;
        _sessionId = sessionId;
        _transport = transport;
    }

    public static Task<EncryptedHttpSession> ConnectAsync(HttpClient http, byte[] pinnedPublicKey,
        CancellationToken cancellationToken = default) => ConnectAsync(http,
            http.BaseAddress ?? throw new ArgumentException("A base address is required.", nameof(http)),
            pinnedPublicKey, cancellationToken);

    public static async Task<EncryptedHttpSession> ConnectAsync(HttpClient http, Uri baseAddress, byte[] pinnedPublicKey,
        CancellationToken cancellationToken = default)
    {
        baseAddress = ServerDiscovery.NormalizeAddress(baseAddress);
        using var handshake = HttpNoiseProtocol.Initiate(pinnedPublicKey);
        var initial = new byte[HttpNoiseProtocol.InitialSize];
        handshake.WriteMessage([], initial);
        var response = await PostAsync(http, new Uri(baseAddress, "api/v1/session"), initial, HttpNoiseProtocol.HandshakeResponseSize,
            null, cancellationToken);
        if (response.Length != HttpNoiseProtocol.HandshakeResponseSize)
        {
            throw new InvalidDataException("Invalid Noise handshake response size.");
        }

        var sessionId = new byte[HttpNoiseProtocol.SessionIdSize];
        HttpNoiseProtocol.ValidatePublicKey(response.AsSpan(0, 32));
        var (length, _, transport) = handshake.ReadMessage(response, sessionId);
        if (length != sessionId.Length || transport is null)
        {
            transport?.Dispose();
            throw new CryptographicException("Incomplete Noise handshake.");
        }

        return new EncryptedHttpSession(http, baseAddress, Convert.ToHexString(sessionId), transport);
    }

    public async Task<PackageResponse> SendAsync(PackageRequest request, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var envelope = request.Clone();
            envelope.RequestId = Guid.NewGuid().ToString("N");
            var record = HttpNoiseProtocol.Encrypt(_transport, envelope);
            var reply = await PostAsync(_http, new Uri(_baseAddress, "api/v1/rpc"), record, HttpNoiseProtocol.MaxRecordSize,
                _sessionId, cancellationToken);
            var response = HttpNoiseProtocol.Decrypt(_transport, reply, PackageResponse.Parser);
            if (response.RequestId != envelope.RequestId || response.ResultCase == PackageResponse.ResultOneofCase.None)
            {
                throw new InvalidDataException("Invalid RPC response.");
            }

            return response;
        }
        catch
        {
            Close();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<byte[]> PostAsync(HttpClient http, Uri route, byte[] body, int limit,
        string? sessionId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(HttpNoiseProtocol.MediaType);
        if (sessionId is not null)
        {
            request.Headers.Add(HttpNoiseProtocol.SessionHeader, sessionId);
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.RequestMessage?.RequestUri != route) throw new InvalidDataException("Unexpected RPC redirect.");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != HttpNoiseProtocol.MediaType)
        {
            throw new InvalidDataException("Expected a binary LingCat response.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await HttpNoiseProtocol.ReadBoundedAsync(stream, limit, timeout.Token);
    }

    public void Dispose()
    {
        _gate.Wait();
        try { Close(); }
        finally { _gate.Release(); }
    }

    private void Close()
    {
        if (!_closed)
        {
            _closed = true;
            _transport.Dispose();
        }
    }
}
