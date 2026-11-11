using FreeSpace.Domain.Common;
using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class QrCodeMatrixTests
{
    private static bool[,] Grid(int version) { int size = 17 + 4 * version; return new bool[size, size]; }

    [Fact] public void Constructor_ValidArguments_ExposeProperties()
    {
        QrCodeMatrix matrix = new(2, QrErrorCorrection.Quartile, 5, Grid(2));
        Assert.Equal(2, matrix.Version);
        Assert.Equal(25, matrix.Size);
        Assert.Equal(5, matrix.Mask);
        Assert.Equal(QrErrorCorrection.Quartile, matrix.ErrorCorrection);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(41)]
    public void Constructor_VersionOutOfRange_Throws(int version) => Assert.Equal("version", TestData.ValidationParameter(() => new QrCodeMatrix(version, QrErrorCorrection.Low, 0, Grid(1))));
    [Theory]
    [InlineData(-1)]
    [InlineData(8)]
    public void Constructor_MaskOutOfRange_Throws(int mask) => Assert.Equal("mask", TestData.ValidationParameter(() => new QrCodeMatrix(1, QrErrorCorrection.Low, mask, Grid(1))));
    [Fact] public void Constructor_UndefinedLevel_Throws() => Assert.Equal("errorCorrection", TestData.ValidationParameter(() => new QrCodeMatrix(1, (QrErrorCorrection)9, 0, Grid(1))));
    [Fact] public void Constructor_NullModules_Throws() => Assert.Equal("modules", TestData.ValidationParameter(() => new QrCodeMatrix(1, QrErrorCorrection.Low, 0, null!)));
    [Fact] public void Constructor_GridOfTheWrongSize_Throws() => Assert.Equal("modules", TestData.ValidationParameter(() => new QrCodeMatrix(1, QrErrorCorrection.Low, 0, Grid(2))));
    [Fact] public void Constructor_NonSquareGrid_Throws() => Assert.Equal("modules", TestData.ValidationParameter(() => new QrCodeMatrix(1, QrErrorCorrection.Low, 0, new bool[21, 20])));
    [Fact] public void Constructor_CopiesTheGrid_SoLaterEditsDoNotLeakIn()
    {
        bool[,] grid = Grid(1);
        QrCodeMatrix matrix = new(1, QrErrorCorrection.Low, 0, grid);
        grid[3, 4] = true;
        Assert.False(matrix.IsDark(4, 3));
    }

    [Fact] public void IsDark_UsesXThenYWhileTheGridIsRowMajor()
    {
        bool[,] grid = Grid(1);
        grid[2, 7] = true; // row (y) 2, column (x) 7
        QrCodeMatrix matrix = new(1, QrErrorCorrection.Low, 0, grid);
        Assert.True(matrix.IsDark(7, 2));
        Assert.False(matrix.IsDark(2, 7));
    }
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(21, 0)]
    [InlineData(0, 21)]
    [InlineData(int.MinValue, int.MinValue)]
    [InlineData(int.MaxValue, 0)]
    public void IsDark_OutsideTheSymbol_IsLight(int x, int y)
    {
        bool[,] grid = Grid(1);
        for (int row = 0; row < 21; row++) for (int column = 0; column < 21; column++) grid[row, column] = true;
        Assert.False(new QrCodeMatrix(1, QrErrorCorrection.Low, 0, grid).IsDark(x, y));
    }
    [Fact] public void IsDark_CornersOfTheSymbol_AreReadable()
    {
        bool[,] grid = Grid(1);
        grid[0, 0] = true; grid[20, 20] = true;
        QrCodeMatrix matrix = new(1, QrErrorCorrection.Low, 0, grid);
        Assert.True(matrix.IsDark(0, 0));
        Assert.True(matrix.IsDark(20, 20));
        Assert.False(matrix.IsDark(20, 0));
    }
}
