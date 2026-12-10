using System.Threading.Channels;

using LingCat.Modules.Messaging.Application;
using LingCat.Protocol.V1;

namespace LingCat.Server.Transport;

internal sealed class RealtimeConnections
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, HashSet<Subscription>> _users = [];

    public IDisposable? Subscribe(Guid user, out ChannelReader<PackageEvent> events)
    {
        lock (_gate)
        {
            events = null!;
            if (!_users.TryGetValue(user, out var connections)) _users.Add(user, connections = []);
            if (connections.Count >= 16) return null;

            var subscription = new Subscription(this, user);
            connections.Add(subscription);
            events = subscription.Queue.Reader;
            return subscription;
        }
    }

    public void Publish(DirectMessageRecipients recipients, ChatMessageInfo message)
    {
        var packet = new PackageEvent { ChatMessageCreated = new ChatMessageCreated { Message = message } };
        lock (_gate)
        {
            PublishTo(recipients.UserAId, packet);
            if (recipients.UserBId != recipients.UserAId) PublishTo(recipients.UserBId, packet);
        }
    }

    private void PublishTo(Guid user, PackageEvent packet)
    {
        if (!_users.TryGetValue(user, out var connections)) return;
        foreach (var connection in connections)
        {
            if (!connection.Queue.Writer.TryWrite(packet))
                connection.Queue.Writer.TryComplete(new IOException("Realtime queue is full; reconnect and sync history."));
        }
    }

    private void Remove(Guid user, Subscription subscription)
    {
        lock (_gate)
        {
            if (_users.TryGetValue(user, out var connections) && connections.Remove(subscription) && connections.Count == 0)
                _users.Remove(user);
            subscription.Queue.Writer.TryComplete();
        }
    }

    private sealed class Subscription(RealtimeConnections owner, Guid user) : IDisposable
    {
        public Channel<PackageEvent> Queue { get; } = Channel.CreateBounded<PackageEvent>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = true
        });

        public void Dispose() => owner.Remove(user, this);
    }
}
