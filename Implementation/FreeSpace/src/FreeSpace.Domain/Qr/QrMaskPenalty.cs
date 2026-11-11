namespace FreeSpace.Domain.Qr;

/// <summary>The four penalty rules of ISO/IEC 18004 §7.8.3 used to choose the mask that scans most reliably.</summary>
internal static class QrMaskPenalty
{
    private const int RunPenalty = 3;
    private const int BlockPenalty = 3;
    private const int FinderLikePenalty = 40;
    private const int BalancePenalty = 10;
    private const int MinimumPenalisedRun = 5;

    /// <summary>Total penalty of a square module grid indexed <c>[row, column]</c> (true = dark); lower is better.</summary>
    public static int Score(bool[,] modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        int size = modules.GetLength(0);
        if (size == 0 || modules.GetLength(1) != size)
            throw new ArgumentException("The module grid must be square and non-empty.", nameof(modules));

        int penalty = 0;
        for (int line = 0; line < size; line++)
        {
            penalty += ScoreLine(modules, size, line, horizontal: true);
            penalty += ScoreLine(modules, size, line, horizontal: false);
        }
        return penalty + ScoreBlocks(modules, size) + ScoreBalance(modules, size);
    }

    /// <summary>Rule 1 (runs of five or more equal modules) and rule 3 (1:1:3:1:1 finder-like patterns) along one line.</summary>
    private static int ScoreLine(bool[,] modules, int size, int line, bool horizontal)
    {
        bool At(int position) => position >= 0 && position < size && (horizontal ? modules[line, position] : modules[position, line]);

        int penalty = 0;
        int runLength = 1;
        for (int position = 1; position < size; position++)
        {
            if (At(position) == At(position - 1))
            {
                runLength++;
                continue;
            }
            penalty += RunScore(runLength);
            runLength = 1;
        }
        penalty += RunScore(runLength);

        // Dark, light, dark x3, light, dark with four light modules before and/or after (outside the symbol counts as light).
        for (int start = 0; start + 7 <= size; start++)
        {
            bool isFinderLike = At(start) && !At(start + 1) && At(start + 2) && At(start + 3) && At(start + 4) && !At(start + 5) && At(start + 6);
            if (!isFinderLike) continue;
            if (!At(start - 1) && !At(start - 2) && !At(start - 3) && !At(start - 4)) penalty += FinderLikePenalty;
            if (!At(start + 7) && !At(start + 8) && !At(start + 9) && !At(start + 10)) penalty += FinderLikePenalty;
        }
        return penalty;
    }

    private static int RunScore(int runLength) => runLength >= MinimumPenalisedRun ? RunPenalty + (runLength - MinimumPenalisedRun) : 0;

    /// <summary>Rule 2: every 2x2 block of one colour.</summary>
    private static int ScoreBlocks(bool[,] modules, int size)
    {
        int penalty = 0;
        for (int row = 0; row < size - 1; row++)
        {
            for (int column = 0; column < size - 1; column++)
            {
                bool color = modules[row, column];
                if (modules[row, column + 1] == color && modules[row + 1, column] == color && modules[row + 1, column + 1] == color)
                    penalty += BlockPenalty;
            }
        }
        return penalty;
    }

    /// <summary>Rule 4: 10 points per started 5 % step the dark-module share is away from 50 %.</summary>
    private static int ScoreBalance(bool[,] modules, int size)
    {
        int darkCount = 0;
        foreach (bool module in modules)
            if (module) darkCount++;
        int total = size * size;
        int deviationSteps = (Math.Abs(darkCount * 20 - total * 10) + total - 1) / total - 1;
        return deviationSteps * BalancePenalty;
    }
}
