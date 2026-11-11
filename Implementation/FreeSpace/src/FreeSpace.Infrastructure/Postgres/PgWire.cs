using System.Buffers.Binary;
using System.Text;

namespace FreeSpace.Infrastructure.Postgres;

/// <summary>Protocol version 3.0 constants and request codes (PostgreSQL "Frontend/Backend Protocol", message formats).</summary>
internal static class PgProtocol
{
    public const int ProtocolVersion3 = 196_608;      // 3 << 16
    public const int SslRequestCode = 80_877_103;
    public const int CancelRequestCode = 80_877_102;
    public const int MaximumMessageLength = 64 * 1024 * 1024;
    public const int MaximumParameterCount = ushort.MaxValue;

    public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
}

/// <summary>Builds one or more frontend messages in a growing buffer. Lengths are patched in when a message ends.</summary>
internal sealed class PgMessageBuilder
{
    private byte[] _buffer = new byte[512];
    private int _length;
    private int _lengthFieldPosition = -1;

    public ReadOnlyMemory<byte> Written => _buffer.AsMemory(0, _length);

    public void Clear()
    {
        _length = 0;
        _lengthFieldPosition = -1;
    }

    /// <summary>Starts a message. <paramref name="typeByte"/> 0 means "no type byte" (startup, SSL and cancel requests).</summary>
    public void Begin(byte typeByte)
    {
        if (_lengthFieldPosition >= 0) throw new InvalidOperationException("The previous message was not ended.");
        if (typeByte != 0) WriteByte(typeByte);
        _lengthFieldPosition = _length;
        WriteInt32(0);
    }

    public void End()
    {
        if (_lengthFieldPosition < 0) throw new InvalidOperationException("No message is open.");
        int messageLength = _length - _lengthFieldPosition;
        if (messageLength > PgProtocol.MaximumMessageLength) throw new PgProtocolException("The message is larger than the supported maximum.");
        BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(_lengthFieldPosition, 4), messageLength);
        _lengthFieldPosition = -1;
    }

    public void WriteByte(byte value)
    {
        Reserve(1);
        _buffer[_length++] = value;
    }

    public void WriteInt16(short value)
    {
        Reserve(2);
        BinaryPrimitives.WriteInt16BigEndian(_buffer.AsSpan(_length, 2), value);
        _length += 2;
    }

    public void WriteInt32(int value)
    {
        Reserve(4);
        BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(_length, 4), value);
        _length += 4;
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        Reserve(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(_length));
        _length += bytes.Length;
    }

    /// <summary>Writes a NUL-terminated UTF-8 string. Strings containing NUL cannot be represented and are rejected.</summary>
    public void WriteCString(string text)
    {
        if (text.Contains('\0')) throw new ArgumentException("A protocol string cannot contain NUL characters.", nameof(text));
        WriteBytes(PgProtocol.Utf8.GetBytes(text));
        WriteByte(0);
    }

    private void Reserve(int additionalBytes)
    {
        if (_length + additionalBytes <= _buffer.Length) return;
        Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + additionalBytes));
    }
}

/// <summary>Bounds-checked reader over one backend message payload.</summary>
internal sealed class PgPayloadReader(byte[] payload)
{
    private int _position;

    public int Remaining => payload.Length - _position;

    public byte ReadByte()
    {
        Require(1);
        return payload[_position++];
    }

    public short ReadInt16()
    {
        Require(2);
        short value = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(_position, 2));
        _position += 2;
        return value;
    }

    public int ReadInt32()
    {
        Require(4);
        int value = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(_position, 4));
        _position += 4;
        return value;
    }

    public byte[] ReadBytes(int count)
    {
        if (count < 0) throw new PgProtocolException("A negative length was found inside a message.");
        Require(count);
        byte[] bytes = payload.AsSpan(_position, count).ToArray();
        _position += count;
        return bytes;
    }

    public string ReadCString()
    {
        int terminator = Array.IndexOf(payload, (byte)0, _position);
        if (terminator < 0) throw new PgProtocolException("A string inside a message is not terminated.");
        string text = Decode(payload.AsSpan(_position, terminator - _position));
        _position = terminator + 1;
        return text;
    }

    public string ReadRemainingAsString()
    {
        string text = Decode(payload.AsSpan(_position));
        _position = payload.Length;
        return text;
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return PgProtocol.Utf8.GetString(bytes); }
        catch (DecoderFallbackException error) { throw new PgProtocolException("The server sent text that is not valid UTF-8.", error); }
    }

    private void Require(int count)
    {
        if (count > Remaining) throw new PgProtocolException("A message ended before all of its fields were read.");
    }
}

internal readonly record struct BackendMessage(byte Type, byte[] Payload);

internal static class PgFraming
{
    /// <summary>Reads exactly one backend message (type byte, int32 length including itself, payload).</summary>
    public static async Task<BackendMessage> ReadMessageAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[5];
        await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1, 4));
        if (length < 4 || length - 4 > PgProtocol.MaximumMessageLength)
            throw new PgProtocolException($"The server announced an invalid message length ({length}).");
        byte[] payload = new byte[length - 4];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return new BackendMessage(header[0], payload);
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        try { await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false); }
        catch (EndOfStreamException error) { throw new PgProtocolException("The server closed the connection in the middle of a message.", error); }
    }

    /// <summary>Parses an ErrorResponse/NoticeResponse payload into its <c>code → text</c> fields.</summary>
    public static Dictionary<char, string> ParseErrorFields(byte[] payload)
    {
        PgPayloadReader reader = new(payload);
        Dictionary<char, string> fields = [];
        while (reader.Remaining > 0)
        {
            byte code = reader.ReadByte();
            if (code == 0) break;
            fields[(char)code] = reader.ReadCString();
        }
        return fields;
    }
}
