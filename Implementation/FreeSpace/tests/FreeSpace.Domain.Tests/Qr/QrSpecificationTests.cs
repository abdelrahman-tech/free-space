using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class QrSpecificationTests
{
    [Theory]
    [InlineData(1, 21)]
    [InlineData(2, 25)]
    [InlineData(7, 45)]
    [InlineData(10, 57)]
    [InlineData(40, 177)]
    public void GetModuleCount_KnownSizes(int version, int expected) => Assert.Equal(expected, QrSpecification.GetModuleCount(version));
    [Theory]
    [InlineData(0)]
    [InlineData(41)]
    [InlineData(-1)]
    public void GetModuleCount_OutOfRange_Throws(int version) => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetModuleCount(version));

    [Theory]
    [InlineData(1, 208)]
    [InlineData(2, 359)]    // 44 codewords + 7 remainder bits
    [InlineData(6, 1383)]   // 172 codewords + 7 remainder bits
    [InlineData(7, 1568)]   // first version with version information, 196 codewords, no remainder
    [InlineData(14, 4651)]  // 581 codewords x 8 + 3 remainder bits
    [InlineData(40, 29648)]
    public void GetRawDataModuleCount_KnownValues(int version, int expected) => Assert.Equal(expected, QrSpecification.GetRawDataModuleCount(version));
    [Fact] public void GetRawDataModuleCount_OutOfRange_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetRawDataModuleCount(41));
    [Fact] public void GetRawDataModuleCount_Increases_WithEveryVersion()
    {
        for (int version = 2; version <= 40; version++)
            Assert.True(QrSpecification.GetRawDataModuleCount(version) > QrSpecification.GetRawDataModuleCount(version - 1), $"version {version}");
    }

    [Theory]
    [InlineData(1, 26)]
    [InlineData(2, 44)]
    [InlineData(3, 70)]
    [InlineData(7, 196)]
    [InlineData(10, 346)]
    [InlineData(20, 1085)]
    [InlineData(40, 3706)]
    public void GetRawCodewordCount_MatchesTheStandardTable(int version, int expected) => Assert.Equal(expected, QrSpecification.GetRawCodewordCount(version));
    [Fact] public void GetRawCodewordCount_IsWholeBytes_RemainderBitsAreOnlyZeroToSeven()
    {
        for (int version = 1; version <= 40; version++)
        {
            int remainder = QrSpecification.GetRawDataModuleCount(version) % 8;
            Assert.True(remainder is 0 or 3 or 4 or 7, $"version {version} has {remainder} remainder bits");
        }
    }

    [Theory]
    [InlineData(1, QrErrorCorrection.Low, 19)]
    [InlineData(1, QrErrorCorrection.Medium, 16)]
    [InlineData(1, QrErrorCorrection.Quartile, 13)]
    [InlineData(1, QrErrorCorrection.High, 9)]
    [InlineData(10, QrErrorCorrection.High, 122)]
    [InlineData(40, QrErrorCorrection.Low, 2956)]
    [InlineData(40, QrErrorCorrection.Medium, 2334)]
    [InlineData(40, QrErrorCorrection.Quartile, 1666)]
    [InlineData(40, QrErrorCorrection.High, 1276)]
    public void GetDataCodewordCount_MatchesTheStandardTable(int version, QrErrorCorrection level, int expected) => Assert.Equal(expected, QrSpecification.GetDataCodewordCount(version, level));
    [Fact] public void GetDataCodewordCount_FallsWithHigherLevels_ForEveryVersion()
    {
        for (int version = 1; version <= 40; version++)
        {
            int low = QrSpecification.GetDataCodewordCount(version, QrErrorCorrection.Low);
            int medium = QrSpecification.GetDataCodewordCount(version, QrErrorCorrection.Medium);
            int quartile = QrSpecification.GetDataCodewordCount(version, QrErrorCorrection.Quartile);
            int high = QrSpecification.GetDataCodewordCount(version, QrErrorCorrection.High);
            Assert.True(low > medium && medium > quartile && quartile > high, $"version {version}: {low}/{medium}/{quartile}/{high}");
        }
    }

    [Theory]
    [InlineData(1, QrErrorCorrection.Low, 7)]
    [InlineData(1, QrErrorCorrection.High, 17)]
    [InlineData(5, QrErrorCorrection.Quartile, 18)]
    [InlineData(40, QrErrorCorrection.High, 30)]
    public void GetEccCodewordsPerBlock_KnownValues(int version, QrErrorCorrection level, int expected) => Assert.Equal(expected, QrSpecification.GetEccCodewordsPerBlock(level, version));
    [Fact] public void GetEccCodewordsPerBlock_UndefinedLevel_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetEccCodewordsPerBlock((QrErrorCorrection)7, 1));
    [Fact] public void GetEccCodewordsPerBlock_VersionZero_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetEccCodewordsPerBlock(QrErrorCorrection.Low, 0));
    [Fact] public void GetEccCodewordsPerBlock_NeverExceedsTheReedSolomonLimit()
    {
        foreach (QrErrorCorrection level in Enum.GetValues<QrErrorCorrection>())
            for (int version = 1; version <= 40; version++)
                Assert.InRange(QrSpecification.GetEccCodewordsPerBlock(level, version), 7, 30);
    }

    [Theory]
    [InlineData(1, QrErrorCorrection.Low, 1)]
    [InlineData(5, QrErrorCorrection.Quartile, 4)]
    [InlineData(10, QrErrorCorrection.Low, 4)]
    [InlineData(40, QrErrorCorrection.Low, 25)]
    [InlineData(40, QrErrorCorrection.High, 81)]
    public void GetBlockCount_KnownValues(int version, QrErrorCorrection level, int expected) => Assert.Equal(expected, QrSpecification.GetBlockCount(level, version));
    [Fact] public void GetBlockCount_UndefinedLevel_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetBlockCount((QrErrorCorrection)(-1), 3));
    [Fact] public void GetBlockCount_Version41_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetBlockCount(QrErrorCorrection.Low, 41));
    // Block counts may fall between versions (Q: 16 blocks at v14, 12 at v15) because ECC per block grows; capacity must not.
    [Fact] public void GetBlockCount_DataCapacityStillGrowsWithEveryVersion()
    {
        foreach (QrErrorCorrection level in Enum.GetValues<QrErrorCorrection>())
            for (int version = 2; version <= 40; version++)
                Assert.True(QrSpecification.GetDataCodewordCount(version, level) > QrSpecification.GetDataCodewordCount(version - 1, level), $"{level} v{version}");
    }
    [Fact] public void GetBlockCount_EveryBlockHasPositiveDataLength_ForEveryVersionAndLevel()
    {
        foreach (QrErrorCorrection level in Enum.GetValues<QrErrorCorrection>())
            for (int version = 1; version <= 40; version++)
            {
                int blocks = QrSpecification.GetBlockCount(level, version);
                int shortBlockLength = QrSpecification.GetRawCodewordCount(version) / blocks;
                Assert.True(shortBlockLength - QrSpecification.GetEccCodewordsPerBlock(level, version) > 0, $"{level} v{version}");
            }
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(9, 8)]
    [InlineData(10, 16)]
    [InlineData(26, 16)]
    [InlineData(27, 16)]
    [InlineData(40, 16)]
    public void GetByteModeCountBits_SwitchesAtVersion10(int version, int expected) => Assert.Equal(expected, QrSpecification.GetByteModeCountBits(version));
    [Fact] public void GetByteModeCountBits_VersionZero_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetByteModeCountBits(0));

    [Theory]
    [InlineData(1, QrErrorCorrection.Low, 17)]
    [InlineData(1, QrErrorCorrection.Medium, 14)]
    [InlineData(1, QrErrorCorrection.Quartile, 11)]
    [InlineData(1, QrErrorCorrection.High, 7)]
    [InlineData(9, QrErrorCorrection.Low, 230)]
    [InlineData(10, QrErrorCorrection.Low, 271)]
    [InlineData(40, QrErrorCorrection.Low, 2953)]
    [InlineData(40, QrErrorCorrection.Medium, 2331)]
    [InlineData(40, QrErrorCorrection.Quartile, 1663)]
    [InlineData(40, QrErrorCorrection.High, 1273)]
    public void GetByteCapacity_MatchesTheStandardCapacityTable(int version, QrErrorCorrection level, int expected) => Assert.Equal(expected, QrSpecification.GetByteCapacity(version, level));

    [Theory]
    [InlineData(QrErrorCorrection.Low, 1)]
    [InlineData(QrErrorCorrection.Medium, 0)]
    [InlineData(QrErrorCorrection.Quartile, 3)]
    [InlineData(QrErrorCorrection.High, 2)]
    public void GetFormatBits_FollowsTheStandardNonMonotonicOrder(QrErrorCorrection level, int expected) => Assert.Equal(expected, QrSpecification.GetFormatBits(level));
    [Fact] public void GetFormatBits_UndefinedLevel_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetFormatBits((QrErrorCorrection)4));
    [Fact] public void GetFormatBits_AreAllDistinct() => Assert.Equal(4, Enum.GetValues<QrErrorCorrection>().Select(QrSpecification.GetFormatBits).Distinct().Count());

    [Fact] public void GetAlignmentPatternPositions_Version1_HasNone() => Assert.Empty(QrSpecification.GetAlignmentPatternPositions(1));
    [Fact] public void GetAlignmentPatternPositions_Version2_IsSixAndEighteen() => Assert.Equal(new[] { 6, 18 }, QrSpecification.GetAlignmentPatternPositions(2));
    [Fact] public void GetAlignmentPatternPositions_Version7_HasThree() => Assert.Equal(new[] { 6, 22, 38 }, QrSpecification.GetAlignmentPatternPositions(7));
    [Fact] public void GetAlignmentPatternPositions_Version32_UsesTheStandardsSpecialStep() => Assert.Equal(new[] { 6, 34, 60, 86, 112, 138 }, QrSpecification.GetAlignmentPatternPositions(32));
    [Fact] public void GetAlignmentPatternPositions_Version36_MatchesTheStandard() => Assert.Equal(new[] { 6, 24, 50, 76, 102, 128, 154 }, QrSpecification.GetAlignmentPatternPositions(36));
    [Fact] public void GetAlignmentPatternPositions_Version40_HasSevenCentres() => Assert.Equal(new[] { 6, 30, 58, 86, 114, 142, 170 }, QrSpecification.GetAlignmentPatternPositions(40));
    [Fact] public void GetAlignmentPatternPositions_LastCentreIsAlwaysSevenFromTheEdge()
    {
        for (int version = 2; version <= 40; version++)
            Assert.Equal(QrSpecification.GetModuleCount(version) - 7, QrSpecification.GetAlignmentPatternPositions(version)[^1]);
    }
    [Fact] public void GetAlignmentPatternPositions_StrictlyIncreasingAndEvenlySpaced()
    {
        for (int version = 2; version <= 40; version++)
        {
            int[] centres = QrSpecification.GetAlignmentPatternPositions(version);
            Assert.Equal(version / 7 + 2, centres.Length);
            for (int index = 1; index < centres.Length; index++) Assert.True(centres[index] > centres[index - 1]);
            Assert.Equal(6, centres[0]);
        }
    }
    [Fact] public void GetAlignmentPatternPositions_Version41_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => QrSpecification.GetAlignmentPatternPositions(41));
}
