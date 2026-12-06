using System.Text;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Qr;

/// <summary>Encodes text or bytes as a Model 2 QR symbol (byte mode, versions 1-40, automatic mask selection).</summary>
public static class QrEncoder
{
    private const int ByteModeIndicator = 0b0100;
    private const int ByteModeIndicatorBits = 4;
    private const int TerminatorBits = 4;
    private const byte FirstPadByte = 0xEC;
    private const byte SecondPadByte = 0x11;

    /// <summary>Encodes <paramref name="text"/> as UTF-8 in the smallest version that fits.</summary>
    public static QrCodeMatrix Encode(string text, QrErrorCorrection errorCorrection, int? forcedMask = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return EncodeBytes(Encoding.UTF8.GetBytes(text), errorCorrection, forcedMask);
    }

    /// <summary>Encodes raw bytes in the smallest version that fits. <paramref name="forcedMask"/> (0-7) bypasses mask scoring.</summary>
    public static QrCodeMatrix EncodeBytes(ReadOnlySpan<byte> data, QrErrorCorrection errorCorrection, int? forcedMask = null)
    {
        if (!Enum.IsDefined(errorCorrection))
            throw new DomainValidationException(nameof(errorCorrection), "errorCorrection is not a known level.");
        if (forcedMask is { } mask)
            Guard.InRange(mask, 0, 7, nameof(forcedMask));

        int version = FindSmallestVersion(data.Length, errorCorrection);
        byte[] dataCodewords = BuildDataCodewords(data, version, errorCorrection);
        byte[] allCodewords = AddErrorCorrectionAndInterleave(dataCodewords, version, errorCorrection);
        return new QrSymbolBuilder(version, errorCorrection).Build(allCodewords, forcedMask);
    }

    /// <summary>Maximum number of payload bytes a symbol of this version and level can hold.</summary>
    public static int GetByteCapacity(int version, QrErrorCorrection errorCorrection)
    {
        Guard.InRange(version, QrSpecification.MinimumVersion, QrSpecification.MaximumVersion, nameof(version));
        if (!Enum.IsDefined(errorCorrection))
            throw new DomainValidationException(nameof(errorCorrection), "errorCorrection is not a known level.");
        return QrSpecification.GetByteCapacity(version, errorCorrection);
    }

    private static int FindSmallestVersion(int byteCount, QrErrorCorrection errorCorrection)
    {
        for (int version = QrSpecification.MinimumVersion; version <= QrSpecification.MaximumVersion; version++)
        {
            if (byteCount <= QrSpecification.GetByteCapacity(version, errorCorrection))
                return version;
        }
        throw new DomainValidationException("data",
            $"{byteCount} bytes exceed the QR capacity of {QrSpecification.GetByteCapacity(QrSpecification.MaximumVersion, errorCorrection)} bytes at this error-correction level.");
    }

    private static byte[] BuildDataCodewords(ReadOnlySpan<byte> data, int version, QrErrorCorrection errorCorrection)
    {
        BitBuffer bits = new();
        bits.Append(ByteModeIndicator, ByteModeIndicatorBits);
        bits.Append(data.Length, QrSpecification.GetByteModeCountBits(version));
        foreach (byte value in data)
            bits.Append(value, 8);

        int capacityBits = QrSpecification.GetDataCodewordCount(version, errorCorrection) * 8;
        bits.Append(0, Math.Min(TerminatorBits, capacityBits - bits.Length));
        bits.Append(0, (8 - bits.Length % 8) % 8);
        for (byte padByte = FirstPadByte; bits.Length < capacityBits; padByte ^= FirstPadByte ^ SecondPadByte)
            bits.Append(padByte, 8);
        return bits.ToBytes();
    }

    private static byte[] AddErrorCorrectionAndInterleave(byte[] dataCodewords, int version, QrErrorCorrection errorCorrection)
    {
        int blockCount = QrSpecification.GetBlockCount(errorCorrection, version);
        int eccPerBlock = QrSpecification.GetEccCodewordsPerBlock(errorCorrection, version);
        int rawCodewords = QrSpecification.GetRawCodewordCount(version);
        int shortBlockCount = blockCount - rawCodewords % blockCount;
        int shortBlockLength = rawCodewords / blockCount;

        byte[] divisor = ReedSolomon.ComputeDivisor(eccPerBlock);
        byte[][] blocks = new byte[blockCount][];
        int offset = 0;
        for (int blockIndex = 0; blockIndex < blockCount; blockIndex++)
        {
            int dataLength = shortBlockLength - eccPerBlock + (blockIndex < shortBlockCount ? 0 : 1);
            ReadOnlySpan<byte> blockData = dataCodewords.AsSpan(offset, dataLength);
            offset += dataLength;

            byte[] block = new byte[shortBlockLength + 1]; // short blocks keep one zero slot so all blocks align
            blockData.CopyTo(block);
            ReedSolomon.ComputeRemainder(blockData, divisor).CopyTo(block, block.Length - eccPerBlock);
            blocks[blockIndex] = block;
        }

        byte[] interleaved = new byte[rawCodewords];
        int writeIndex = 0;
        for (int column = 0; column < blocks[0].Length; column++)
        {
            for (int blockIndex = 0; blockIndex < blockCount; blockIndex++)
            {
                bool isPaddingSlot = column == shortBlockLength - eccPerBlock && blockIndex < shortBlockCount;
                if (!isPaddingSlot)
                    interleaved[writeIndex++] = blocks[blockIndex][column];
            }
        }
        return interleaved;
    }

    private sealed class BitBuffer
    {
        private readonly List<bool> _bits = [];

        public int Length => _bits.Count;

        /// <summary>Appends the low <paramref name="bitCount"/> bits of <paramref name="value"/>, most significant first.</summary>
        public void Append(int value, int bitCount)
        {
            for (int bitIndex = bitCount - 1; bitIndex >= 0; bitIndex--)
                _bits.Add(((value >> bitIndex) & 1) != 0);
        }

        public byte[] ToBytes()
        {
            byte[] bytes = new byte[(_bits.Count + 7) / 8];
            for (int bitIndex = 0; bitIndex < _bits.Count; bitIndex++)
            {
                if (_bits[bitIndex])
                    bytes[bitIndex >> 3] |= (byte)(0x80 >> (bitIndex & 7));
            }
            return bytes;
        }
    }
}
