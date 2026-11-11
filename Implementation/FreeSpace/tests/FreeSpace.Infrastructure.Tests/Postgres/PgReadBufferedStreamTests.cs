using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgReadBufferedStreamTests
{
    /// <summary>A non-seekable stream that serves reads from a script and records writes, like a socket.</summary>
    private sealed class FakeSocketStream(byte[] incoming) : Stream
    {
        private int _readPosition;
        public List<int> ReadSizes { get; } = [];
        public MemoryStream Written { get; } = new();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            int count = Math.Min(destination.Length, incoming.Length - _readPosition);
            ReadSizes.Add(destination.Length);
            incoming.AsMemory(_readPosition, count).CopyTo(destination);
            _readPosition += count;
            return ValueTask.FromResult(count);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default) { Written.Write(source.Span); return ValueTask.CompletedTask; }
        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static byte[] Sequence(int length) => Enumerable.Range(0, length).Select(value => (byte)value).ToArray();

    [Fact]
    public async Task ReadAsync_ManySmallReads_NeedOnlyOneSocketRead()
    {
        FakeSocketStream socket = new(Sequence(100));
        PgReadBufferedStream stream = new(socket, 64);
        byte[] one = new byte[1];
        for (int index = 0; index < 50; index++)
        {
            Assert.Equal(1, await stream.ReadAsync(one));
            Assert.Equal((byte)index, one[0]);
        }
        Assert.Equal(1, socket.ReadSizes.Count(size => size == 64));
    }

    [Fact]
    public async Task ReadAsync_RequestLargerThanTheBuffer_BypassesIt()
    {
        FakeSocketStream socket = new(Sequence(200));
        PgReadBufferedStream stream = new(socket, 64);
        byte[] big = new byte[150];
        Assert.Equal(150, await stream.ReadAsync(big));
        Assert.Equal(Sequence(150), big);
        Assert.Equal(0, stream.BufferedCount);
    }

    [Fact]
    public async Task ReadAsync_AtEndOfStream_ReturnsZero()
    {
        PgReadBufferedStream stream = new(new FakeSocketStream([]), 64);
        Assert.Equal(0, await stream.ReadAsync(new byte[4]));
    }

    [Fact]
    public async Task ReadAsync_ZeroLengthDestination_ReturnsZeroWithoutTouchingTheSocket()
    {
        FakeSocketStream socket = new(Sequence(10));
        PgReadBufferedStream stream = new(socket, 64);
        Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty));
        Assert.Empty(socket.ReadSizes);
    }

    [Fact]
    public async Task ReadAsync_ReadExactlyAcrossBufferRefills_ReturnsTheWholeSequence()
    {
        PgReadBufferedStream stream = new(new FakeSocketStream(Sequence(250)), 64);
        byte[] all = new byte[250];
        await stream.ReadExactlyAsync(all);
        Assert.Equal(Sequence(250), all);
    }

    [Fact]
    public async Task WriteAsync_WhileUnreadDataIsBuffered_PassesThroughInsteadOfThrowing()
    {
        FakeSocketStream socket = new(Sequence(50));
        PgReadBufferedStream stream = new(socket, 64);
        await stream.ReadExactlyAsync(new byte[10]);
        Assert.Equal(40, stream.BufferedCount);
        await stream.WriteAsync(new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, socket.Written.ToArray());
        byte[] rest = new byte[40];
        await stream.ReadExactlyAsync(rest);
        Assert.Equal(Sequence(50)[10..], rest);
    }

    [Fact]
    public async Task WriteAsync_IsNotBuffered()
    {
        FakeSocketStream socket = new([]);
        PgReadBufferedStream stream = new(socket, 64);
        await stream.WriteAsync(new byte[] { 9 });
        Assert.Equal(1L, socket.Written.Length);
    }

    [Fact]
    public async Task WriteAsync_LargePayload_IsForwardedInOneCall()
    {
        FakeSocketStream socket = new([]);
        PgReadBufferedStream stream = new(socket, 64);
        await stream.WriteAsync(new byte[10_000]);
        Assert.Equal(10_000L, socket.Written.Length);
    }

    [Fact]
    public async Task WriteAsync_EmptyPayload_WritesNothing()
    {
        FakeSocketStream socket = new([]);
        PgReadBufferedStream stream = new(socket, 64);
        await stream.WriteAsync(ReadOnlyMemory<byte>.Empty);
        Assert.Equal(0L, socket.Written.Length);
    }

    [Fact]
    public async Task WriteAsync_InterleavedWithReads_KeepsBothDirectionsIntact()
    {
        FakeSocketStream socket = new(Sequence(20));
        PgReadBufferedStream stream = new(socket, 64);
        byte[] chunk = new byte[5];
        for (int round = 0; round < 4; round++)
        {
            await stream.WriteAsync(new byte[] { (byte)round });
            await stream.ReadExactlyAsync(chunk);
            Assert.Equal(Sequence(20)[(round * 5)..((round + 1) * 5)], chunk);
        }
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, socket.Written.ToArray());
    }

    [Fact] public void Unsupported_Seek_Throws() => Assert.Throws<NotSupportedException>(() => new PgReadBufferedStream(new FakeSocketStream([])).Seek(0, SeekOrigin.Begin));
    [Fact] public void Unsupported_Length_Throws() => Assert.Throws<NotSupportedException>(() => _ = new PgReadBufferedStream(new FakeSocketStream([])).Length);
    [Fact] public void Unsupported_PositionGetter_Throws() => Assert.Throws<NotSupportedException>(() => _ = new PgReadBufferedStream(new FakeSocketStream([])).Position);
    [Fact] public void Unsupported_PositionSetter_Throws() => Assert.Throws<NotSupportedException>(() => new PgReadBufferedStream(new FakeSocketStream([])).Position = 1);
    [Fact] public void Unsupported_SetLength_Throws() => Assert.Throws<NotSupportedException>(() => new PgReadBufferedStream(new FakeSocketStream([])).SetLength(1));
}
