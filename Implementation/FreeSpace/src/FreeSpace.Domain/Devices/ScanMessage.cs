using System.Buffers.Binary;
using System.Text;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Devices;

/// <summary>
/// Builds the exact byte string a device signs for a scan: <c>"FS1" ‖ len(nonce) ‖ nonce ‖ len(token) ‖ token ‖ deviceId</c>
/// (lengths are 16-bit big-endian, <c>deviceId</c> is the 16-byte RFC 4122 big-endian form). Length prefixes make the
/// encoding unambiguous, so a signature cannot be reused for a different (nonce, token) split. The browser client must
/// build the identical bytes (see <c>wwwroot/js/scan-message.js</c>).
/// </summary>
public static class ScanMessage
{
    public const int MaximumTokenLength = 128;

    private static readonly byte[] FormatMarker = "FS1"u8.ToArray();

    public static byte[] Build(ReadOnlySpan<byte> nonce, string qrToken, Guid deviceId)
    {
        if (nonce.Length is < ScanChallenge.MinimumNonceLength or > ScanChallenge.MaximumNonceLength)
            throw new DomainValidationException(nameof(nonce), $"nonce must be {ScanChallenge.MinimumNonceLength}-{ScanChallenge.MaximumNonceLength} bytes.");
        string token = Guard.RequiredText(qrToken, nameof(qrToken), MaximumTokenLength);
        Guard.NotEmpty(deviceId, nameof(deviceId));

        byte[] tokenBytes = Encoding.UTF8.GetBytes(token);
        byte[] message = new byte[FormatMarker.Length + 2 + nonce.Length + 2 + tokenBytes.Length + 16];
        Span<byte> cursor = message;

        FormatMarker.CopyTo(cursor);
        cursor = cursor[FormatMarker.Length..];
        BinaryPrimitives.WriteUInt16BigEndian(cursor, (ushort)nonce.Length);
        cursor = cursor[2..];
        nonce.CopyTo(cursor);
        cursor = cursor[nonce.Length..];
        BinaryPrimitives.WriteUInt16BigEndian(cursor, (ushort)tokenBytes.Length);
        cursor = cursor[2..];
        tokenBytes.CopyTo(cursor);
        cursor = cursor[tokenBytes.Length..];
        deviceId.TryWriteBytes(cursor, bigEndian: true, out _);
        return message;
    }
}
