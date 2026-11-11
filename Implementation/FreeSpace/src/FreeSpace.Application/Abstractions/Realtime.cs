using FreeSpace.Domain.Rooms;

namespace FreeSpace.Application.Abstractions;

/// <summary>Raised whenever a room changes (status flip, created, edited or deleted) so boards can refresh.</summary>
public sealed record RoomStatusChanged(Guid RoomId, string RoomCode, RoomStatus Status, DateTimeOffset ChangedAt);

/// <summary>Observer hub of the diagram's <c>RoomStatusPublisher</c> (NFR-1: status visible within 2 seconds).</summary>
public interface IRoomStatusPublisher
{
    /// <summary>Registers a client; subscribing again with the same id replaces (and completes) the earlier subscription.</summary>
    IRoomStatusSubscription Subscribe(string clientId);

    /// <summary>Removes a client. Unknown ids are ignored.</summary>
    void Unsubscribe(string clientId);

    /// <summary>Delivers the room's current state to every subscriber without ever blocking the caller.</summary>
    void Broadcast(Room room, DateTimeOffset changedAt);
}

public interface IRoomStatusSubscription : IAsyncDisposable
{
    string ClientId { get; }

    IAsyncEnumerable<RoomStatusChanged> ReadAllAsync(CancellationToken cancellationToken);
}
