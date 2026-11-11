using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class ReedSolomonTests
{
    [Theory]
    [InlineData(0, 77, 0)]
    [InlineData(77, 0, 0)]
    [InlineData(1, 200, 200)]
    [InlineData(2, 128, 29)]      // x^8 reduces to x^4+x^3+x^2+1 = 0x1D
    [InlineData(2, 2, 4)]
    [InlineData(255, 1, 255)]
    public void Multiply_KnownProducts(int left, int right, int expected) => Assert.Equal((byte)expected, ReedSolomon.Multiply((byte)left, (byte)right));

    [Fact]
    public void Multiply_IsCommutativeOverTheWholeField()
    {
        for (int left = 0; left < 256; left++)
            for (int right = left; right < 256; right++)
                Assert.Equal(ReedSolomon.Multiply((byte)left, (byte)right), ReedSolomon.Multiply((byte)right, (byte)left));
    }

    [Fact]
    public void Multiply_EveryNonZeroElementHasAnInverse()
    {
        for (int element = 1; element < 256; element++)
        {
            bool hasInverse = false;
            for (int candidate = 1; candidate < 256 && !hasInverse; candidate++)
                hasInverse = ReedSolomon.Multiply((byte)element, (byte)candidate) == 1;
            Assert.True(hasInverse, $"{element} has no multiplicative inverse");
        }
    }

    [Fact]
    public void Multiply_PowersOfTwoCycleWithOrder255()
    {
        byte value = 1;
        for (int exponent = 1; exponent <= 255; exponent++)
        {
            value = ReedSolomon.Multiply(value, 2);
            if (exponent < 255) Assert.NotEqual((byte)1, value);
        }
        Assert.Equal((byte)1, value);
    }

    [Fact]
    public void Multiply_DistributesOverXor()
    {
        for (int factor = 1; factor < 256; factor += 17)
            for (int leftAddend = 0; leftAddend < 256; leftAddend += 13)
                for (int rightAddend = 0; rightAddend < 256; rightAddend += 11)
                    Assert.Equal((byte)(ReedSolomon.Multiply((byte)factor, (byte)leftAddend) ^ ReedSolomon.Multiply((byte)factor, (byte)rightAddend)), ReedSolomon.Multiply((byte)factor, (byte)(leftAddend ^ rightAddend)));
    }

    [Fact] public void ComputeDivisor_Degree1_IsXPlusOne() => Assert.Equal(new byte[] { 1 }, ReedSolomon.ComputeDivisor(1));
    [Fact] public void ComputeDivisor_Degree2_IsXSquaredPlus3XPlus2() => Assert.Equal(new byte[] { 3, 2 }, ReedSolomon.ComputeDivisor(2));
    [Fact] public void ComputeDivisor_Degree7_MatchesTheStandardGeneratorPolynomial() => Assert.Equal(new byte[] { 127, 122, 154, 164, 11, 68, 117 }, ReedSolomon.ComputeDivisor(7));
    [Fact] public void ComputeDivisor_HasRequestedLength() => Assert.Equal(30, ReedSolomon.ComputeDivisor(30).Length);
    [Fact] public void ComputeDivisor_MaximumDegree255_IsAccepted() => Assert.Equal(255, ReedSolomon.ComputeDivisor(255).Length);
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(256)]
    public void ComputeDivisor_OutOfRangeDegree_Throws(int degree) => Assert.Throws<ArgumentOutOfRangeException>(() => ReedSolomon.ComputeDivisor(degree));

    [Fact]
    public void ComputeRemainder_HelloWorldVersion1M_MatchesTheKnownReferenceVector()
    {
        byte[] data = [32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17];
        Assert.Equal(new byte[] { 196, 35, 39, 119, 235, 215, 231, 226, 93, 23 }, ReedSolomon.ComputeRemainder(data, ReedSolomon.ComputeDivisor(10)));
    }
    [Fact] public void ComputeRemainder_EmptyData_IsAllZeros() => Assert.Equal(new byte[10], ReedSolomon.ComputeRemainder([], ReedSolomon.ComputeDivisor(10)));
    [Fact] public void ComputeRemainder_AllZeroData_IsAllZeros() => Assert.Equal(new byte[7], ReedSolomon.ComputeRemainder(new byte[50], ReedSolomon.ComputeDivisor(7)));
    [Fact] public void ComputeRemainder_NullDivisor_Throws() => Assert.Throws<ArgumentNullException>(() => ReedSolomon.ComputeRemainder([1], null!));
    [Fact]
    public void ComputeRemainder_IsLinear()
    {
        byte[] divisor = ReedSolomon.ComputeDivisor(10);
        byte[] first = [1, 2, 3, 4, 5, 6];
        byte[] second = [9, 8, 7, 6, 5, 4];
        byte[] sum = first.Zip(second, (a, b) => (byte)(a ^ b)).ToArray();
        byte[] expected = ReedSolomon.ComputeRemainder(first, divisor).Zip(ReedSolomon.ComputeRemainder(second, divisor), (a, b) => (byte)(a ^ b)).ToArray();
        Assert.Equal(expected, ReedSolomon.ComputeRemainder(sum, divisor));
    }
    [Fact]
    public void ComputeRemainder_DataFollowedByItsRemainder_HasZeroRemainder()
    {
        byte[] divisor = ReedSolomon.ComputeDivisor(10);
        byte[] data = [10, 20, 30, 40, 50, 60, 70, 80];
        byte[] codeword = [.. data, .. ReedSolomon.ComputeRemainder(data, divisor)];
        Assert.Equal(new byte[10], ReedSolomon.ComputeRemainder(codeword, divisor));
    }
    [Fact]
    public void ComputeRemainder_SingleBitFlip_ChangesTheRemainder()
    {
        byte[] divisor = ReedSolomon.ComputeDivisor(10);
        byte[] data = [10, 20, 30, 40];
        byte[] flipped = [10, 20, 31, 40];
        Assert.NotEqual(ReedSolomon.ComputeRemainder(data, divisor), ReedSolomon.ComputeRemainder(flipped, divisor));
    }
}
