namespace FreeSpace.Infrastructure.Postgres;

/// <summary>
/// Buffers reads only. The protocol interleaves reads and writes on one socket, and the server may push asynchronous messages
/// (notices, parameter changes, notifications) between commands, so the read buffer can be non-empty when the next command is
/// written. <see cref="BufferedStream"/> refuses that on non-seekable streams; this wrapper passes writes straight through.
/// Reads are cheap even for tiny messages because one socket read can serve many 5-byte headers.
/// </summary>
internal sealed class PgReadBufferedStream(Stream inner, int bufferSize = 16 * 1024) : Stream
{
    private readonly byte[] _buffer = new byte[bufferSize];
    private int _position;
    private int _length;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>Bytes already received from the socket but not yet consumed (for tests).</summary>
    public int BufferedCount => _length - _position;

    public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (destination.Length == 0) return 0;
        if (_position == _length)
        {
            if (destination.Length >= _buffer.Length) return await inner.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
            int received = await inner.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (received == 0) return 0;
            _position = 0;
            _length = received;
        }
        int count = Math.Min(destination.Length, _length - _position);
        _buffer.AsMemory(_position, count).CopyTo(destination);
        _position += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default) => inner.WriteAsync(source, cancellationToken);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.WriteAsync(buffer, offset, count, cancellationToken);

    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override void Flush() => inner.Flush();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
