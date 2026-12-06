using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Qr;

/// <summary>Version/level dependent constants and formulas from ISO/IEC 18004 (Model 2 symbols, versions 1-40).</summary>
internal static class QrSpecification
{
    public const int MinimumVersion = 1;
    public const int MaximumVersion = 40;

    private const int ByteModeIndicatorBits = 4;

    // Rows: Low, Medium, Quartile, High. Columns: version 0 (unused) to 40.
    private static readonly int[][] EccCodewordsPerBlock =
    [
        [0, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28],
        [0, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        [0, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
    ];

    private static readonly int[][] BlockCounts =
    [
        [0, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25],
        [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49],
        [0, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68],
        [0, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81],
    ];

    /// <summary>Modules per side: 17 + 4 × version.</summary>
    public static int GetModuleCount(int version)
    {
        RequireVersion(version);
        return version * 4 + 17;
    }

    /// <summary>Modules that can carry data or error correction (everything except function patterns), including remainder bits.</summary>
    public static int GetRawDataModuleCount(int version)
    {
        RequireVersion(version);
        int modules = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            int alignmentCount = version / 7 + 2;
            modules -= (25 * alignmentCount - 10) * alignmentCount - 55;
            if (version >= 7)
                modules -= 36; // two 3x6 version-information blocks
        }
        return modules;
    }

    /// <summary>Whole 8-bit codewords in the symbol (data + error correction).</summary>
    public static int GetRawCodewordCount(int version) => GetRawDataModuleCount(version) / 8;

    public static int GetEccCodewordsPerBlock(QrErrorCorrection errorCorrection, int version)
    {
        RequireVersion(version);
        return EccCodewordsPerBlock[RequireLevel(errorCorrection)][version];
    }

    public static int GetBlockCount(QrErrorCorrection errorCorrection, int version)
    {
        RequireVersion(version);
        return BlockCounts[RequireLevel(errorCorrection)][version];
    }

    /// <summary>Codewords left for the payload after error correction.</summary>
    public static int GetDataCodewordCount(int version, QrErrorCorrection errorCorrection)
        => GetRawCodewordCount(version)
           - GetEccCodewordsPerBlock(errorCorrection, version) * GetBlockCount(errorCorrection, version);

    /// <summary>Character-count field width in byte mode: 8 bits up to version 9, 16 bits afterwards.</summary>
    public static int GetByteModeCountBits(int version)
    {
        RequireVersion(version);
        return version <= 9 ? 8 : 16;
    }

    /// <summary>Maximum payload bytes in byte mode for the given version and level.</summary>
    public static int GetByteCapacity(int version, QrErrorCorrection errorCorrection)
    {
        int availableBits = GetDataCodewordCount(version, errorCorrection) * 8
                            - ByteModeIndicatorBits - GetByteModeCountBits(version);
        return Math.Max(0, availableBits / 8);
    }

    /// <summary>The two format-information bits for a level (note the non-monotonic order: L=01, M=00, Q=11, H=10).</summary>
    public static int GetFormatBits(QrErrorCorrection errorCorrection)
        => RequireLevel(errorCorrection) switch
        {
            0 => 1,
            1 => 0,
            2 => 3,
            _ => 2,
        };

    /// <summary>Centre coordinates (used for both axes) of the alignment patterns; empty for version 1.</summary>
    public static int[] GetAlignmentPatternPositions(int version)
    {
        RequireVersion(version);
        if (version == 1) return [];

        int count = version / 7 + 2;
        int step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        int[] positions = new int[count];
        positions[0] = 6;
        int position = GetModuleCount(version) - 7;
        for (int index = count - 1; index >= 1; index--, position -= step)
            positions[index] = position;
        return positions;
    }

    private static void RequireVersion(int version)
    {
        if (version < MinimumVersion || version > MaximumVersion)
            throw new ArgumentOutOfRangeException(nameof(version), version, "QR version must be 1-40.");
    }

    private static int RequireLevel(QrErrorCorrection errorCorrection)
    {
        int level = (int)errorCorrection;
        if (!Enum.IsDefined(errorCorrection))
            throw new ArgumentOutOfRangeException(nameof(errorCorrection), errorCorrection, "Unknown error-correction level.");
        return level;
    }
}
