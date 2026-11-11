using FreeSpace.Domain.Qr;

namespace FreeSpace.Domain.Tests.Qr;

/// <summary>
/// Test-only QR "decoder" written from the specification (not from the encoder): it reads format/version information,
/// unmasks, de-interleaves the blocks, checks every Reed–Solomon block and parses byte mode.
/// </summary>
internal static class QrMatrixReader
{
    public static (QrErrorCorrection ErrorCorrection, int Mask)? ReadFormat(QrCodeMatrix matrix, bool secondCopy)
    {
        int size = matrix.Size;
        int rawBits = 0;
        for (int bit = 0; bit < 15; bit++)
        {
            (int column, int row) = secondCopy ? SecondFormatPosition(bit, size) : FirstFormatPosition(bit);
            if (matrix.IsDark(column, row)) rawBits |= 1 << bit;
        }

        int unmasked = rawBits ^ 0x5412;
        int data = unmasked >> 10;
        int remainder = data;
        for (int step = 0; step < 10; step++) remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        if ((data << 10 | remainder) != unmasked) return null; // not a valid BCH(15,5) codeword

        QrErrorCorrection level = (data >> 3) switch { 1 => QrErrorCorrection.Low, 0 => QrErrorCorrection.Medium, 3 => QrErrorCorrection.Quartile, _ => QrErrorCorrection.High };
        return (level, data & 7);
    }

    public static int? ReadVersionInformation(QrCodeMatrix matrix, bool transposedCopy)
    {
        int size = matrix.Size;
        int bits = 0;
        for (int bit = 0; bit < 18; bit++)
        {
            int near = size - 11 + bit % 3;
            int far = bit / 3;
            bool dark = transposedCopy ? matrix.IsDark(far, near) : matrix.IsDark(near, far);
            if (dark) bits |= 1 << bit;
        }
        int version = bits >> 12;
        int remainder = version;
        for (int step = 0; step < 12; step++) remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
        return (version << 12 | remainder) == bits ? version : null;
    }

    /// <summary>Decodes the payload bytes, or throws <see cref="InvalidDataException"/> if any structural check fails.</summary>
    public static byte[] ReadPayload(QrCodeMatrix matrix)
    {
        byte[] codewords = ReadCodewords(matrix);
        byte[] data = DeinterleaveAndVerify(codewords, matrix.Version, matrix.ErrorCorrection);
        return ParseByteMode(data, matrix.Version);
    }

    public static byte[] ReadCodewords(QrCodeMatrix matrix)
    {
        int size = matrix.Size;
        bool[,] isFunction = BuildFunctionMap(matrix.Version);
        int rawCodewords = QrSpecification.GetRawCodewordCount(matrix.Version);
        byte[] codewords = new byte[rawCodewords];
        int bitIndex = 0;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vertical = 0; vertical < size; vertical++)
            {
                for (int offset = 0; offset < 2; offset++)
                {
                    int column = right - offset;
                    bool upward = ((right + 1) & 2) == 0;
                    int row = upward ? size - 1 - vertical : vertical;
                    if (isFunction[row, column] || bitIndex >= rawCodewords * 8) continue;
                    bool dark = matrix.IsDark(column, row) ^ MaskApplies(matrix.Mask, column, row);
                    if (dark) codewords[bitIndex >> 3] |= (byte)(0x80 >> (bitIndex & 7));
                    bitIndex++;
                }
            }
        }
        return codewords;
    }

    public static bool MaskApplies(int mask, int column, int row) => mask switch
    {
        0 => (column + row) % 2 == 0,
        1 => row % 2 == 0,
        2 => column % 3 == 0,
        3 => (column + row) % 3 == 0,
        4 => (column / 3 + row / 2) % 2 == 0,
        5 => column * row % 2 + column * row % 3 == 0,
        6 => (column * row % 2 + column * row % 3) % 2 == 0,
        7 => ((column + row) % 2 + column * row % 3) % 2 == 0,
        _ => throw new ArgumentOutOfRangeException(nameof(mask)),
    };

    /// <summary>Marks finder+separator+format areas, timing patterns, alignment patterns and version blocks.</summary>
    public static bool[,] BuildFunctionMap(int version)
    {
        int size = QrSpecification.GetModuleCount(version);
        bool[,] map = new bool[size, size];

        for (int row = 0; row <= 8; row++)
            for (int column = 0; column <= 8; column++) map[row, column] = true;                       // top-left finder, separator, format
        for (int row = 0; row <= 8; row++)
            for (int column = size - 8; column < size; column++) map[row, column] = true;              // top-right
        for (int row = size - 8; row < size; row++)
            for (int column = 0; column <= 8; column++) map[row, column] = true;                       // bottom-left (incl. dark module)
        for (int index = 0; index < size; index++) { map[6, index] = true; map[index, 6] = true; }

        int[] centers = QrSpecification.GetAlignmentPatternPositions(version);
        for (int row = 0; row < centers.Length; row++)
        {
            for (int column = 0; column < centers.Length; column++)
            {
                bool overlapsFinder = (row == 0 && column == 0) || (row == 0 && column == centers.Length - 1) || (row == centers.Length - 1 && column == 0);
                if (overlapsFinder) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++) map[centers[row] + dy, centers[column] + dx] = true;
            }
        }

        if (version >= 7)
        {
            for (int row = 0; row < 6; row++)
                for (int column = size - 11; column < size - 8; column++) { map[row, column] = true; map[column, row] = true; }
        }
        return map;
    }

    private static byte[] DeinterleaveAndVerify(byte[] codewords, int version, QrErrorCorrection level)
    {
        int blockCount = QrSpecification.GetBlockCount(level, version);
        int eccLength = QrSpecification.GetEccCodewordsPerBlock(level, version);
        int raw = QrSpecification.GetRawCodewordCount(version);
        int shortBlocks = blockCount - raw % blockCount;
        int shortLength = raw / blockCount;

        byte[][] dataBlocks = new byte[blockCount][];
        byte[][] eccBlocks = new byte[blockCount][];
        for (int block = 0; block < blockCount; block++)
        {
            dataBlocks[block] = new byte[shortLength - eccLength + (block < shortBlocks ? 0 : 1)];
            eccBlocks[block] = new byte[eccLength];
        }

        int index = 0;
        int eccStartColumn = shortLength + 1 - eccLength;
        for (int column = 0; column <= shortLength; column++)
        {
            for (int block = 0; block < blockCount; block++)
            {
                if (column == shortLength - eccLength && block < shortBlocks) continue;
                byte value = codewords[index++];
                if (column < dataBlocks[block].Length) dataBlocks[block][column] = value;
                else eccBlocks[block][column - eccStartColumn] = value;
            }
        }
        if (index != raw) throw new InvalidDataException("Codeword walk did not consume every codeword.");

        byte[] divisor = ReedSolomon.ComputeDivisor(eccLength);
        for (int block = 0; block < blockCount; block++)
        {
            if (!ReedSolomon.ComputeRemainder(dataBlocks[block], divisor).AsSpan().SequenceEqual(eccBlocks[block]))
                throw new InvalidDataException($"Reed-Solomon check failed for block {block}.");
        }
        return dataBlocks.SelectMany(block => block).ToArray();
    }

    private static byte[] ParseByteMode(byte[] data, int version)
    {
        int bitPosition = 0;
        int ReadBits(int count)
        {
            int value = 0;
            for (int bit = 0; bit < count; bit++, bitPosition++)
                value = value << 1 | ((data[bitPosition >> 3] >> (7 - (bitPosition & 7))) & 1);
            return value;
        }

        if (ReadBits(4) != 0b0100) throw new InvalidDataException("Not byte mode.");
        int length = ReadBits(QrSpecification.GetByteModeCountBits(version));
        byte[] payload = new byte[length];
        for (int index = 0; index < length; index++) payload[index] = (byte)ReadBits(8);
        return payload;
    }

    private static (int X, int Y) FirstFormatPosition(int bit) => bit switch
    {
        <= 5 => (8, bit),
        6 => (8, 7),
        7 => (8, 8),
        8 => (7, 8),
        _ => (14 - bit, 8),
    };

    private static (int X, int Y) SecondFormatPosition(int bit, int size) => bit < 8 ? (size - 1 - bit, 8) : (8, size - 15 + bit);
}
