using System.Text;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class QrEncoderTests
{
    private static byte[] Payload(int length, int seed = 1)
    {
        byte[] bytes = new byte[length];
        Random random = new(seed);
        random.NextBytes(bytes);
        return bytes;
    }

    private static QrCodeMatrix EncodeToVersion(int version, QrErrorCorrection level)
        => QrEncoder.EncodeBytes(Payload(QrEncoder.GetByteCapacity(version, level)), level);

    [Fact] public void Encode_ShortAscii_UsesVersion1() { QrCodeMatrix matrix = QrEncoder.Encode("HELLO", QrErrorCorrection.Medium); Assert.Equal(1, matrix.Version); Assert.Equal(21, matrix.Size); }
    [Fact] public void Encode_EmptyString_IsAValidVersion1Symbol() => Assert.Equal(0, QrMatrixReader.ReadPayload(QrEncoder.Encode("", QrErrorCorrection.Low)).Length);
    [Fact] public void Encode_NullText_Throws() => Assert.Throws<ArgumentNullException>(() => QrEncoder.Encode(null!, QrErrorCorrection.Low));
    [Fact] public void Encode_CountsUtf8BytesNotCharacters() => Assert.Equal(2, QrEncoder.Encode(new string('é', 9), QrErrorCorrection.Low).Version); // 18 bytes > 17
    [Fact] public void Encode_MultiByteText_RoundTripsAsUtf8() => Assert.Equal("Free Space — مساحة ✓", Encoding.UTF8.GetString(QrMatrixReader.ReadPayload(QrEncoder.Encode("Free Space — مساحة ✓", QrErrorCorrection.Medium))));
    [Fact] public void Encode_RecordsTheRequestedLevel() => Assert.Equal(QrErrorCorrection.High, QrEncoder.Encode("column", QrErrorCorrection.High).ErrorCorrection);
    [Fact] public void Encode_IsDeterministic() => Assert.Equal(Dump(QrEncoder.Encode("https://college.edu/scan.html?t=abc", QrErrorCorrection.Medium)), Dump(QrEncoder.Encode("https://college.edu/scan.html?t=abc", QrErrorCorrection.Medium)));
    [Fact] public void Encode_TypicalScanUrl_RoundTrips()
    {
        string url = "https://freespace.college.edu/scan.html?t=" + new string('A', 43);
        Assert.Equal(url, Encoding.UTF8.GetString(QrMatrixReader.ReadPayload(QrEncoder.Encode(url, QrErrorCorrection.Medium))));
    }
    [Fact] public void Encode_DifferentTexts_GiveDifferentSymbols() => Assert.NotEqual(Dump(QrEncoder.Encode("room-A", QrErrorCorrection.Medium)), Dump(QrEncoder.Encode("room-B", QrErrorCorrection.Medium)));
    [Fact] public void Encode_HigherLevelNeverUsesASmallerVersion() => Assert.True(QrEncoder.Encode(new string('z', 60), QrErrorCorrection.High).Version >= QrEncoder.Encode(new string('z', 60), QrErrorCorrection.Low).Version);

    [Theory]
    [InlineData(QrErrorCorrection.Low, 17, 1)]
    [InlineData(QrErrorCorrection.Low, 18, 2)]
    [InlineData(QrErrorCorrection.Medium, 14, 1)]
    [InlineData(QrErrorCorrection.Medium, 15, 2)]
    [InlineData(QrErrorCorrection.High, 7, 1)]
    [InlineData(QrErrorCorrection.Low, 230, 9)]
    [InlineData(QrErrorCorrection.Low, 231, 10)]
    [InlineData(QrErrorCorrection.Low, 2953, 40)]
    public void EncodeBytes_ChoosesTheSmallestVersionAtCapacityBoundaries(QrErrorCorrection level, int length, int expectedVersion)
        => Assert.Equal(expectedVersion, QrEncoder.EncodeBytes(Payload(length), level).Version);
    [Fact] public void EncodeBytes_OneByteOverTheLargestCapacity_Throws() => Assert.Equal("data", TestData.ValidationParameter(() => QrEncoder.EncodeBytes(Payload(2954), QrErrorCorrection.Low)));
    [Fact] public void EncodeBytes_UndefinedLevel_Throws() => Assert.Equal("errorCorrection", TestData.ValidationParameter(() => QrEncoder.EncodeBytes(Payload(3), (QrErrorCorrection)9)));
    [Theory]
    [InlineData(-1)]
    [InlineData(8)]
    [InlineData(100)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void MaskValidation_OutOfRange_Throws(int mask) => Assert.Equal("forcedMask", TestData.ValidationParameter(() => QrEncoder.EncodeBytes(Payload(3), QrErrorCorrection.Low, mask)));

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void ForcedMask_IsUsedAndReadableFromBothFormatCopies(int mask)
    {
        QrCodeMatrix matrix = QrEncoder.EncodeBytes(Payload(40, mask), QrErrorCorrection.Quartile, mask);
        Assert.Equal(mask, matrix.Mask);
        Assert.Equal((QrErrorCorrection.Quartile, mask), QrMatrixReader.ReadFormat(matrix, secondCopy: false));
        Assert.Equal((QrErrorCorrection.Quartile, mask), QrMatrixReader.ReadFormat(matrix, secondCopy: true));
    }
    [Fact] public void ForcedMask_DifferentMasksGiveDifferentSymbols() => Assert.NotEqual(Dump(QrEncoder.EncodeBytes(Payload(30), QrErrorCorrection.Low, 0)), Dump(QrEncoder.EncodeBytes(Payload(30), QrErrorCorrection.Low, 1)));
    [Fact] public void ForcedMask_AutomaticSelectionPicksAValidMask() => Assert.InRange(QrEncoder.EncodeBytes(Payload(100), QrErrorCorrection.Medium).Mask, 0, 7);

    [Theory]
    [InlineData(QrErrorCorrection.Low, 0, 1, 1)]
    [InlineData(QrErrorCorrection.Low, 1, 1, 2)]
    [InlineData(QrErrorCorrection.Low, 17, 3, 3)]
    [InlineData(QrErrorCorrection.Medium, 100, 5, 4)]
    [InlineData(QrErrorCorrection.Quartile, 300, 7, 5)]
    [InlineData(QrErrorCorrection.High, 500, 11, 6)]
    [InlineData(QrErrorCorrection.Low, 1000, 13, 7)]
    [InlineData(QrErrorCorrection.Medium, 1500, 17, 8)]
    [InlineData(QrErrorCorrection.High, 1273, 19, 9)]
    [InlineData(QrErrorCorrection.Low, 2953, 23, 10)]
    public void RoundTrip_DecodesTheExactPayloadAndPassesEveryReedSolomonBlock(QrErrorCorrection level, int length, int seed, int caseNumber)
    {
        byte[] payload = Payload(length, seed);
        QrCodeMatrix matrix = QrEncoder.EncodeBytes(payload, level);
        Assert.Equal(payload, QrMatrixReader.ReadPayload(matrix));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(6)] [InlineData(7)] [InlineData(10)]
    [InlineData(21)] [InlineData(32)] [InlineData(35)] [InlineData(39)] [InlineData(40)]
    public void FunctionPatterns_FinderTimingAndDarkModuleAreInPlace(int version)
    {
        QrCodeMatrix matrix = EncodeToVersion(version, QrErrorCorrection.Low);
        int size = matrix.Size;
        foreach ((int cornerX, int cornerY) in new[] { (0, 0), (size - 7, 0), (0, size - 7) })
        {
            for (int offset = 0; offset < 7; offset++)
            {
                Assert.True(matrix.IsDark(cornerX + offset, cornerY), "finder top edge");
                Assert.True(matrix.IsDark(cornerX + offset, cornerY + 6), "finder bottom edge");
                Assert.True(matrix.IsDark(cornerX, cornerY + offset), "finder left edge");
                Assert.True(matrix.IsDark(cornerX + 6, cornerY + offset), "finder right edge");
            }
            Assert.True(matrix.IsDark(cornerX + 3, cornerY + 3), "finder centre");
            Assert.False(matrix.IsDark(cornerX + 1, cornerY + 1), "finder light ring");
        }
        for (int index = 8; index < size - 8; index++)
        {
            Assert.Equal(index % 2 == 0, matrix.IsDark(index, 6));
            Assert.Equal(index % 2 == 0, matrix.IsDark(6, index));
        }
        Assert.True(matrix.IsDark(8, size - 8), "the always-dark module");
    }

    [Theory]
    [InlineData(7)] [InlineData(8)] [InlineData(14)] [InlineData(21)] [InlineData(27)]
    [InlineData(28)] [InlineData(34)] [InlineData(35)] [InlineData(36)] [InlineData(40)]
    public void VersionInformation_IsValidBchInBothCopiesFromVersion7(int version)
    {
        QrCodeMatrix matrix = EncodeToVersion(version, QrErrorCorrection.Medium);
        Assert.Equal(version, QrMatrixReader.ReadVersionInformation(matrix, transposedCopy: false));
        Assert.Equal(version, QrMatrixReader.ReadVersionInformation(matrix, transposedCopy: true));
    }
    [Theory]
    [InlineData(2, 18, 18)]
    [InlineData(7, 22, 22)]
    [InlineData(7, 6, 22)]
    [InlineData(7, 38, 38)]
    [InlineData(14, 66, 66)]
    [InlineData(40, 170, 170)]
    public void AlignmentPattern_HasDarkCentreLightRingAndDarkOuterRing(int version, int centreX, int centreY)
    {
        QrCodeMatrix matrix = EncodeToVersion(version, QrErrorCorrection.Low);
        Assert.True(matrix.IsDark(centreX, centreY), "centre");
        foreach ((int dx, int dy) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) })
            Assert.False(matrix.IsDark(centreX + dx, centreY + dy), $"ring ({dx},{dy})");
        for (int offset = -2; offset <= 2; offset++)
        {
            Assert.True(matrix.IsDark(centreX + offset, centreY - 2), "outer top");
            Assert.True(matrix.IsDark(centreX + offset, centreY + 2), "outer bottom");
            Assert.True(matrix.IsDark(centreX - 2, centreY + offset), "outer left");
            Assert.True(matrix.IsDark(centreX + 2, centreY + offset), "outer right");
        }
    }

    [Theory]
    [InlineData(1, 17)] [InlineData(5, 106)] [InlineData(9, 230)] [InlineData(10, 271)] [InlineData(20, 858)]
    [InlineData(26, 1367)] [InlineData(27, 1465)] [InlineData(33, 2068)] [InlineData(39, 2809)] [InlineData(40, 2953)]
    public void EncodeBytesCapacity_EveryVersionRoundTripsAtItsExactCapacity(int version, int expectedCapacity)
    {
        Assert.Equal(expectedCapacity, QrEncoder.GetByteCapacity(version, QrErrorCorrection.Low));
        byte[] payload = Payload(expectedCapacity, version);
        QrCodeMatrix matrix = QrEncoder.EncodeBytes(payload, QrErrorCorrection.Low);
        Assert.Equal(version, matrix.Version);
        Assert.Equal(payload, QrMatrixReader.ReadPayload(matrix));
    }

    [Theory]
    [InlineData(1, QrErrorCorrection.Low, 17)]
    [InlineData(1, QrErrorCorrection.High, 7)]
    [InlineData(40, QrErrorCorrection.Low, 2953)]
    [InlineData(40, QrErrorCorrection.High, 1273)]
    [InlineData(10, QrErrorCorrection.Quartile, 151)]
    public void GetByteCapacity_ReturnsTheDocumentedCapacity(int version, QrErrorCorrection level, int expected) => Assert.Equal(expected, QrEncoder.GetByteCapacity(version, level));
    [Theory]
    [InlineData(0)]
    [InlineData(41)]
    public void GetByteCapacity_VersionOutOfRange_Throws(int version) => Assert.Equal("version", TestData.ValidationParameter(() => QrEncoder.GetByteCapacity(version, QrErrorCorrection.Low)));
    [Fact] public void GetByteCapacity_UndefinedLevel_Throws() => Assert.Equal("errorCorrection", TestData.ValidationParameter(() => QrEncoder.GetByteCapacity(1, (QrErrorCorrection)5)));
    [Fact] public void GetByteCapacity_GrowsWithEveryVersion()
    {
        for (int version = 2; version <= 40; version++)
            Assert.True(QrEncoder.GetByteCapacity(version, QrErrorCorrection.Medium) > QrEncoder.GetByteCapacity(version - 1, QrErrorCorrection.Medium), $"version {version}");
    }

    private static string Dump(QrCodeMatrix matrix)
    {
        StringBuilder builder = new();
        for (int row = 0; row < matrix.Size; row++) for (int column = 0; column < matrix.Size; column++) builder.Append(matrix.IsDark(column, row) ? '1' : '0');
        return builder.ToString();
    }
}
