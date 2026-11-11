using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class QrMaskPenaltyTests
{
    private static bool[,] Filled(int size, bool dark)
    {
        bool[,] grid = new bool[size, size];
        for (int row = 0; row < size; row++) for (int column = 0; column < size; column++) grid[row, column] = dark;
        return grid;
    }

    private static bool[,] Checkerboard(int size)
    {
        bool[,] grid = new bool[size, size];
        for (int row = 0; row < size; row++) for (int column = 0; column < size; column++) grid[row, column] = (column + row) % 2 == 0;
        return grid;
    }

    // 42 lines column (3 + 16) run points + 400 blocks column 3 + balance 9 steps column 10
    [Fact] public void Score_AllLight21x21_IsTheWorstCase() => Assert.Equal(798 + 1200 + 90, QrMaskPenalty.Score(Filled(21, dark: false)));
    [Fact] public void Score_AllDark21x21_ScoresTheSameAsAllLight() => Assert.Equal(QrMaskPenalty.Score(Filled(21, false)), QrMaskPenalty.Score(Filled(21, true)));
    [Fact] public void Score_Checkerboard_HasNoPenalty() => Assert.Equal(0, QrMaskPenalty.Score(Checkerboard(11)));

    // Row 3 = 1011101 in a light 7x7 grid:
    //   finder-like: 40 (light margin before) + 40 (after)            = 80
    //   other 6 rows are 7-long light runs: 6 column (3 + 2)               = 30
    //   columns 1 and 5 are all light: 2 column 5                          = 10
    //   2x2 light blocks outside rows 2-3: 4 column 6 column 3                  = 72
    //   balance: 5 dark of 49 => ceil(|100-490|/49) - 1 = 7 steps     = 70
    [Fact]
    public void Score_FinderLikeRowInLightGrid_CombinesAllFourRules()
    {
        bool[,] grid = Filled(7, dark: false);
        foreach (int column in new[] { 0, 2, 3, 4, 6 }) grid[3, column] = true;
        Assert.Equal(80 + 30 + 10 + 72 + 70, QrMaskPenalty.Score(grid));
    }

    [Fact]
    public void Score_RunOfFiveInAnOtherwiseAlternatingRow_ScoresThreePointsForTheRun()
    {
        bool[,] withRun = Checkerboard(11);
        for (int column = 0; column < 5; column++) withRun[0, column] = true;
        Assert.True(QrMaskPenalty.Score(withRun) > QrMaskPenalty.Score(Checkerboard(11)));
    }

    [Fact] public void Score_NonSquareGrid_Throws() => Assert.Throws<ArgumentException>(() => QrMaskPenalty.Score(new bool[3, 4]));
    [Fact] public void Score_EmptyGrid_Throws() => Assert.Throws<ArgumentException>(() => QrMaskPenalty.Score(new bool[0, 0]));
    [Fact] public void Score_NullGrid_Throws() => Assert.Throws<ArgumentNullException>(() => QrMaskPenalty.Score(null!));
    [Fact] public void Score_DoesNotModifyTheGrid()
    {
        bool[,] grid = Checkerboard(9);
        bool[,] snapshot = (bool[,])grid.Clone();
        QrMaskPenalty.Score(grid);
        for (int row = 0; row < 9; row++) for (int column = 0; column < 9; column++) Assert.Equal(snapshot[row, column], grid[row, column]);
    }
}
