using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Realtime;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Security;

public sealed class RoomStatusPublisherTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static LectureHall Hall(string code = "A-101", RoomStatus status = RoomStatus.Available)
        => new(Guid.CreateVersion7(), code, "Main", 1, 100, status, 90, 0, false);

    /// <summary>Reads up to <paramref name="count"/> events, giving up after two seconds so a bug fails instead of hanging.</summary>
    private static async Task<List<RoomStatusChanged>> ReadAsync(IRoomStatusSubscription subscription, int count)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
        List<RoomStatusChanged> received = [];
        try
        {
            await foreach (RoomStatusChanged change in subscription.ReadAllAsync(timeout.Token))
            {
                received.Add(change);
                if (received.Count == count) break;
            }
        }
        catch (OperationCanceledException) { }
        return received;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_BufferBelowOne_Throws(int bufferSize) => Assert.Equal("bufferSize", TestData.ValidationParameter(() => new RoomStatusPublisher(bufferSize)));
    [Fact] public void Constructor_BufferOfOne_IsAccepted() => Assert.NotNull(new RoomStatusPublisher(1));
    [Fact] public void Constructor_DefaultBuffer_IsAccepted() => Assert.NotNull(new RoomStatusPublisher());

    [Fact] public async Task Subscribe_RegistersTheClient() { RoomStatusPublisher publisher = new(); await using IRoomStatusSubscription subscription = publisher.Subscribe("tab-1"); Assert.Equal(1, publisher.SubscriberCount); Assert.Equal("tab-1", subscription.ClientId); }
    [Fact] public async Task Subscribe_TrimsTheClientId() { RoomStatusPublisher publisher = new(); await using IRoomStatusSubscription subscription = publisher.Subscribe("  tab-1 "); Assert.Equal("tab-1", subscription.ClientId); }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Subscribe_BlankClientId_Throws(string? clientId) => Assert.Equal("clientId", TestData.ValidationParameter(() => new RoomStatusPublisher().Subscribe(clientId!)));
    [Fact] public void Subscribe_ClientIdOverTheLimit_Throws() => Assert.Throws<DomainValidationException>(() => new RoomStatusPublisher().Subscribe(new string('c', 101)));
    [Fact]
    public async Task Subscribe_SameIdAgain_ReplacesAndCompletesTheOldStream()
    {
        RoomStatusPublisher publisher = new();
        await using IRoomStatusSubscription first = publisher.Subscribe("tab");
        await using IRoomStatusSubscription second = publisher.Subscribe("tab");
        Assert.Equal(1, publisher.SubscriberCount);
        Assert.Empty(await ReadAsync(first, 1)); // completed immediately, no events, no hang
        publisher.Broadcast(Hall(), Now);
        Assert.Single(await ReadAsync(second, 1));
    }

    [Fact] public async Task Unsubscribe_RemovesTheClient() { RoomStatusPublisher publisher = new(); await using IRoomStatusSubscription subscription = publisher.Subscribe("tab"); publisher.Unsubscribe("tab"); Assert.Equal(0, publisher.SubscriberCount); }
    [Fact] public void Unsubscribe_UnknownClient_IsIgnored() { RoomStatusPublisher publisher = new(); publisher.Unsubscribe("ghost"); Assert.Equal(0, publisher.SubscriberCount); }
    [Fact] public void Unsubscribe_NullClient_IsIgnored() { RoomStatusPublisher publisher = new(); publisher.Unsubscribe(null!); Assert.Equal(0, publisher.SubscriberCount); }
    [Fact] public async Task Unsubscribe_EndsTheClientsStream() { RoomStatusPublisher publisher = new(); await using IRoomStatusSubscription subscription = publisher.Subscribe("tab"); publisher.Unsubscribe("tab"); Assert.Empty(await ReadAsync(subscription, 1)); }
    [Fact] public async Task Unsubscribe_IdIsTrimmedLikeSubscribe() { RoomStatusPublisher publisher = new(); await using IRoomStatusSubscription subscription = publisher.Subscribe("tab"); publisher.Unsubscribe(" tab "); Assert.Equal(0, publisher.SubscriberCount); }

    [Fact]
    public async Task Broadcast_DeliversToEverySubscriber()
    {
        RoomStatusPublisher publisher = new();
        await using IRoomStatusSubscription first = publisher.Subscribe("a");
        await using IRoomStatusSubscription second = publisher.Subscribe("b");
        publisher.Broadcast(Hall(), Now);
        Assert.Single(await ReadAsync(first, 1));
        Assert.Single(await ReadAsync(second, 1));
    }
    [Fact] public void Broadcast_WithoutSubscribers_DoesNothing() { new RoomStatusPublisher().Broadcast(Hall(), Now); }
    [Fact] public void Broadcast_NullRoom_Throws() => Assert.Throws<ArgumentNullException>(() => new RoomStatusPublisher().Broadcast(null!, Now));
    [Fact]
    public async Task Broadcast_CarriesTheRoomsCurrentState()
    {
        RoomStatusPublisher publisher = new();
        await using IRoomStatusSubscription subscription = publisher.Subscribe("a");
        LectureHall hall = Hall("B-7", RoomStatus.Available);
        publisher.Broadcast(hall, Now);
        RoomStatusChanged change = (await ReadAsync(subscription, 1)).Single();
        Assert.Equal((hall.Id, "B-7", RoomStatus.Available, Now), (change.RoomId, change.RoomCode, change.Status, change.ChangedAt));
    }
    [Fact]
    public async Task Broadcast_PreservesOrder()
    {
        RoomStatusPublisher publisher = new();
        await using IRoomStatusSubscription subscription = publisher.Subscribe("a");
        foreach (string code in new[] { "R1", "R2", "R3" }) publisher.Broadcast(Hall(code), Now);
        Assert.Equal(new[] { "R1", "R2", "R3" }, (await ReadAsync(subscription, 3)).Select(change => change.RoomCode).ToArray());
    }
    [Fact]
    public async Task Broadcast_FullBuffer_DropsTheOldestEvents()
    {
        RoomStatusPublisher publisher = new(bufferSize: 2);
        await using IRoomStatusSubscription subscription = publisher.Subscribe("slow");
        for (int index = 1; index <= 5; index++) publisher.Broadcast(Hall($"R{index}"), Now);
        Assert.Equal(new[] { "R4", "R5" }, (await ReadAsync(subscription, 2)).Select(change => change.RoomCode).ToArray());
    }
    [Fact]
    public async Task Broadcast_AStalledSubscriberNeverBlocksTheCaller()
    {
        RoomStatusPublisher publisher = new(bufferSize: 1);
        await using IRoomStatusSubscription stalled = publisher.Subscribe("stalled");
        await using IRoomStatusSubscription healthy = publisher.Subscribe("healthy");
        Task<List<RoomStatusChanged>> healthyReader = ReadAsync(healthy, 1000);
        for (int index = 0; index < 1000; index++) publisher.Broadcast(Hall(), Now);
        Assert.True((await healthyReader).Count >= 1);
    }
    [Fact]
    public async Task Broadcast_AfterDispose_NothingIsDelivered()
    {
        RoomStatusPublisher publisher = new();
        IRoomStatusSubscription subscription = publisher.Subscribe("a");
        await subscription.DisposeAsync();
        publisher.Broadcast(Hall(), Now);
        Assert.Empty(await ReadAsync(subscription, 1));
    }
    [Fact]
    public async Task Broadcast_ConcurrentBroadcastsAreAllDelivered()
    {
        RoomStatusPublisher publisher = new(bufferSize: 1000);
        await using IRoomStatusSubscription subscription = publisher.Subscribe("a");
        Task<List<RoomStatusChanged>> reader = ReadAsync(subscription, 400);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => { for (int index = 0; index < 100; index++) publisher.Broadcast(Hall(), Now); })));
        Assert.Equal(400, (await reader).Count);
    }

    [Fact] public async Task DisposeAsync_RemovesTheClient() { RoomStatusPublisher publisher = new(); IRoomStatusSubscription subscription = publisher.Subscribe("a"); await subscription.DisposeAsync(); Assert.Equal(0, publisher.SubscriberCount); }
    [Fact] public async Task DisposeAsync_CalledTwice_IsSafe() { RoomStatusPublisher publisher = new(); IRoomStatusSubscription subscription = publisher.Subscribe("a"); await subscription.DisposeAsync(); await subscription.DisposeAsync(); Assert.Equal(0, publisher.SubscriberCount); }
    [Fact]
    public async Task DisposeAsync_OfAReplacedSubscription_DoesNotRemoveTheNewOne()
    {
        RoomStatusPublisher publisher = new();
        IRoomStatusSubscription old = publisher.Subscribe("tab");
        await using IRoomStatusSubscription current = publisher.Subscribe("tab");
        await old.DisposeAsync();
        Assert.Equal(1, publisher.SubscriberCount);
        publisher.Broadcast(Hall(), Now);
        Assert.Single(await ReadAsync(current, 1));
    }
    [Fact]
    public async Task DisposeAsync_WhileAReaderWaits_EndsTheReader()
    {
        RoomStatusPublisher publisher = new();
        IRoomStatusSubscription subscription = publisher.Subscribe("a");
        Task<List<RoomStatusChanged>> reader = ReadAsync(subscription, 1);
        await Task.Delay(50);
        await subscription.DisposeAsync();
        Assert.Empty(await reader);
    }
    [Fact]
    public async Task DisposeAsync_CancellationOfTheReaderToken_StopsReading()
    {
        RoomStatusPublisher publisher = new();
        await using IRoomStatusSubscription subscription = publisher.Subscribe("a");
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => { await foreach (RoomStatusChanged _ in subscription.ReadAllAsync(cancel.Token)) { } });
    }
}
