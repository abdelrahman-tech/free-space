using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class QrSymbolBuilderTests
{
    private static byte[] Codewords(int version, byte fill = 0xA5) => Enumerable.Repeat(fill, QrSpecification.GetRawCodewordCount(version)).ToArray();

    private static bool[,] ToGrid(QrCodeMatrix matrix)
    {
        bool[,] grid = new bool[matrix.Size, matrix.Size];
        for (int row = 0; row < matrix.Size; row++) for (int column = 0; column < matrix.Size; column++) grid[row, column] = matrix.IsDark(column, row);
        return grid;
    }

    private static string Dump(QrCodeMatrix matrix) => string.Concat(ToGrid(matrix).Cast<bool>().Select(dark => dark ? '1' : '0'));

    [Fact] public void Build_WrongCodewordCount_Throws() => Assert.Throws<ArgumentException>(() => new QrSymbolBuilder(1, QrErrorCorrection.Low).Build(new byte[25], null));
    [Fact] public void Build_TooManyCodewords_Throws() => Assert.Throws<ArgumentException>(() => new QrSymbolBuilder(1, QrErrorCorrection.Low).Build(new byte[27], null));
    [Fact] public void Build_PropagatesVersionAndLevel()
    {
        QrCodeMatrix matrix = new QrSymbolBuilder(3, QrErrorCorrection.High).Build(Codewords(3), 2);
        Assert.Equal(3, matrix.Version);
        Assert.Equal(QrErrorCorrection.High, matrix.ErrorCorrection);
        Assert.Equal(2, matrix.Mask);
    }
    [Fact] public void Build_CalledTwiceOnTheSameBuilder_ReturnsTheSameSymbol_EvenWithRemainderBits()
    {
        QrSymbolBuilder builder = new(2, QrErrorCorrection.Low); // version 2 carries 7 remainder bits
        Assert.Equal(Dump(builder.Build(Codewords(2), null)), Dump(builder.Build(Codewords(2), null)));
    }
    [Fact] public void Build_CalledTwiceWithAForcedMask_ReturnsTheSameSymbol()
    {
        QrSymbolBuilder builder = new(2, QrErrorCorrection.Low);
        Assert.Equal(Dump(builder.Build(Codewords(2), 3)), Dump(builder.Build(Codewords(2), 3)));
    }
    [Fact] public void Build_RemainderBitsStayLightBeforeMasking()
    {
        const int version = 2;
        QrCodeMatrix matrix = new QrSymbolBuilder(version, QrErrorCorrection.Low).Build(Codewords(version, 0xFF), 0);
        bool[,] isFunction = QrMatrixReader.BuildFunctionMap(version);
        int unmaskedDarkModules = 0;
        for (int row = 0; row < matrix.Size; row++)
            for (int column = 0; column < matrix.Size; column++)
                if (!isFunction[row, column] && (matrix.IsDark(column, row) ^ QrMatrixReader.MaskApplies(0, column, row))) unmaskedDarkModules++;
        Assert.Equal(QrSpecification.GetRawCodewordCount(version) * 8, unmaskedDarkModules); // all-ones data, remainder bits light
    }
    [Fact] public void Build_AutomaticMask_HasTheLowestPenaltyOfAllEight()
    {
        byte[] codewords = Enumerable.Range(0, QrSpecification.GetRawCodewordCount(5)).Select(index => (byte)(index * 37)).ToArray();
        int[] scores = Enumerable.Range(0, 8).Select(mask => QrMaskPenalty.Score(ToGrid(new QrSymbolBuilder(5, QrErrorCorrection.Medium).Build(codewords, mask)))).ToArray();
        QrCodeMatrix automatic = new QrSymbolBuilder(5, QrErrorCorrection.Medium).Build(codewords, null);
        Assert.Equal(scores.Min(), scores[automatic.Mask]);
        Assert.Equal(Array.IndexOf(scores, scores.Min()), automatic.Mask); // ties resolve to the lowest mask number
    }
    [Fact] public void Build_AutomaticMaskOnUniformData_AvoidsTheWorstMask()
    {
        byte[] codewords = Codewords(4, 0x00);
        int[] scores = Enumerable.Range(0, 8).Select(mask => QrMaskPenalty.Score(ToGrid(new QrSymbolBuilder(4, QrErrorCorrection.Low).Build(codewords, mask)))).ToArray();
        Assert.True(scores[new QrSymbolBuilder(4, QrErrorCorrection.Low).Build(codewords, null).Mask] < scores.Max());
    }
    [Fact] public void Build_TwoBuildersAreIndependent() => Assert.Equal(Dump(new QrSymbolBuilder(3, QrErrorCorrection.Low).Build(Codewords(3), 1)), Dump(new QrSymbolBuilder(3, QrErrorCorrection.Low).Build(Codewords(3), 1)));
    [Fact] public void Build_ReturnedMatrixIsNotAffectedByALaterBuild()
    {
        QrSymbolBuilder builder = new(2, QrErrorCorrection.Low);
        QrCodeMatrix first = builder.Build(Codewords(2, 0x00), 0);
        string before = Dump(first);
        builder.Build(Codewords(2, 0xFF), 5);
        Assert.Equal(before, Dump(first));
    }
}
