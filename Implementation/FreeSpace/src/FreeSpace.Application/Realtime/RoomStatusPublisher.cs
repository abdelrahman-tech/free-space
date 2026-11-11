using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FreeSpace.Application.Abstractions;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;

namespace FreeSpace.Application.Realtime;

/// <summary>
/// In-process fan-out of <see cref="RoomStatusChanged"/> events. Each client has a small bounded buffer that drops its
/// oldest event when full, so a stalled browser can never block check-ins or other viewers.
/// </summary>
public sealed class RoomStatusPublisher : IRoomStatusPublisher
{
    public const int DefaultBufferSize = 64;
    public const int MaximumClientIdLength = 100;

    private readonly int _bufferSize;
    private readonly ConcurrentDictionary<string, Channel<RoomStatusChanged>> _clients = new(StringComparer.Ordinal);

    public RoomStatusPublisher(int bufferSize = DefaultBufferSize)
    {
        if (bufferSize < 1)
            throw new DomainValidationException(nameof(bufferSize), "bufferSize must be at least 1.");
        _bufferSize = bufferSize;
    }

    public int SubscriberCount => _clients.Count;

    public IRoomStatusSubscription Subscribe(string clientId)
    {
        string validatedId = Guard.RequiredText(clientId, nameof(clientId), MaximumClientIdLength);
        Channel<RoomStatusChanged> channel = Channel.CreateBounded<RoomStatusChanged>(new BoundedChannelOptions(_bufferSize)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        if (_clients.TryGetValue(validatedId, out Channel<RoomStatusChanged>? replaced))
            replaced.Writer.TryComplete();
        _clients[validatedId] = channel;
        return new Subscription(validatedId, channel, this);
    }

    public void Unsubscribe(string clientId)
    {
        if (clientId is not null && _clients.TryRemove(clientId.Trim(), out Channel<RoomStatusChanged>? channel))
            channel.Writer.TryComplete();
    }

    public void Broadcast(Room room, DateTimeOffset changedAt)
    {
        ArgumentNullException.ThrowIfNull(room);
        RoomStatusChanged change = new(room.Id, room.Code, room.Status, changedAt);
        foreach (Channel<RoomStatusChanged> channel in _clients.Values)
            channel.Writer.TryWrite(change);
    }

    private void Release(string clientId, Channel<RoomStatusChanged> channel)
    {
        // Only remove our own registration: a newer subscription with the same id must survive our disposal.
        _clients.TryRemove(new KeyValuePair<string, Channel<RoomStatusChanged>>(clientId, channel));
        channel.Writer.TryComplete();
    }

    private sealed class Subscription(string clientId, Channel<RoomStatusChanged> channel, RoomStatusPublisher owner) : IRoomStatusSubscription
    {
        private int _disposed;

        public string ClientId { get; } = clientId;

        public async IAsyncEnumerable<RoomStatusChanged> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (RoomStatusChanged change in channel.Reader.ReadAllAsync(cancellationToken))
                yield return change;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Release(ClientId, channel);
            return ValueTask.CompletedTask;
        }
    }
}
