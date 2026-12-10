using System.Security.Cryptography;

using LingCat.Protocol;

namespace LingCat.Server.Transport;

internal sealed class HttpSessions(IConfiguration configuration, TimeProvider clock) : BackgroundService
{
    private readonly byte[] _privateKey = ConfiguredAccounts.ReadKey(configuration["Transport:PrivateKey"],
        "Transport:PrivateKey");
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private bool _disposed;

    public byte[]? Open(byte[] initial)
    {
        HttpNoiseProtocol.ValidatePublicKey(initial.AsSpan(0, 32));
        // Copy under the lock so service shutdown cannot erase a key in use.
        byte[] key;
        lock (_lock)
        {
            if (_disposed || _sessions.Count >= 1024) return null;
            key = (byte[])_privateKey.Clone();
        }

        try
        {
            using var handshake = HttpNoiseProtocol.Respond(key);
            handshake.ReadMessage(initial, []);
            var id = RandomNumberGenerator.GetBytes(HttpNoiseProtocol.SessionIdSize);
            var response = new byte[HttpNoiseProtocol.HandshakeResponseSize];
            var (_, _, transport) = handshake.WriteMessage(id, response);
            lock (_lock)
            {
                if (_disposed || _sessions.Count >= 1024)
                {
                    transport.Dispose();
                    return null;
                }

                var session = new Session(transport, clock.GetUtcNow().AddMinutes(2));
                if (_sessions.TryAdd(Convert.ToHexString(id), session)) return response;
                transport.Dispose();
                return null;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public Session? Acquire(string id)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(id, out var session) || session.Busy || session.ExpiresAt <= clock.GetUtcNow())
            {
                return null;
            }

            session.Busy = true;
            return session;
        }
    }

    public void Release(string id, Session session, bool keep)
    {
        lock (_lock)
        {
            if (_disposed || !keep || session.ExpiresAt <= clock.GetUtcNow())
            {
                _sessions.Remove(id);
                session.Transport.Dispose();
            }
            else
            {
                session.Busy = false;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            lock (_lock)
            {
                var now = clock.GetUtcNow();
                foreach (var (id, session) in _sessions)
                {
                    if (!session.Busy && session.ExpiresAt <= now)
                    {
                        _sessions.Remove(id);
                        session.Transport.Dispose();
                    }
                }
            }
        }
    }

    public override void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            CryptographicOperations.ZeroMemory(_privateKey);
            foreach (var (id, session) in _sessions)
            {
                if (session.Busy) continue;
                _sessions.Remove(id);
                session.Transport.Dispose();
            }
        }

        base.Dispose();
    }

    internal sealed class Session(Noise.Transport transport, DateTimeOffset expiresAt)
    {
        public Noise.Transport Transport { get; } = transport;
        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;
        public bool Busy { get; set; }
        public Guid? UserId { get; set; }
        public int RemainingLoginAttempts { get; set; } = 3;
    }
}
