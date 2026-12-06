namespace FreeSpace.Domain.Qr;

/// <summary>Draws the function patterns, places the codewords, chooses the best mask and emits a <see cref="QrCodeMatrix"/>.</summary>
internal sealed class QrSymbolBuilder
{
    private readonly int _version;
    private readonly int _size;
    private readonly QrErrorCorrection _errorCorrection;
    private readonly bool[,] _modules;
    private readonly bool[,] _isFunctionModule;

    public QrSymbolBuilder(int version, QrErrorCorrection errorCorrection)
    {
        _version = version;
        _size = QrSpecification.GetModuleCount(version);
        _errorCorrection = errorCorrection;
        _modules = new bool[_size, _size];
        _isFunctionModule = new bool[_size, _size];
        DrawFunctionPatterns();
    }

    /// <summary>Places <paramref name="codewords"/> (data + ECC, interleaved) and applies <paramref name="forcedMask"/> or the lowest-penalty mask.</summary>
    public QrCodeMatrix Build(byte[] codewords, int? forcedMask)
    {
        if (codewords.Length != QrSpecification.GetRawCodewordCount(_version))
            throw new ArgumentException("Codeword count does not match the symbol version.", nameof(codewords));

        ClearDataModules();
        DrawCodewords(codewords);
        int chosenMask = forcedMask ?? FindLowestPenaltyMask();
        ApplyMask(chosenMask);
        DrawFormatBits(chosenMask);
        return new QrCodeMatrix(_version, _errorCorrection, chosenMask, _modules);
    }

    /// <summary>Resets every non-function module so that <see cref="Build"/> can be called repeatedly with identical results.</summary>
    private void ClearDataModules()
    {
        for (int row = 0; row < _size; row++)
            for (int column = 0; column < _size; column++)
                if (!_isFunctionModule[row, column])
                    _modules[row, column] = false;
    }

    private int FindLowestPenaltyMask()
    {
        int bestMask = 0;
        int lowestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask);
            DrawFormatBits(mask);
            int penalty = QrMaskPenalty.Score(_modules);
            if (penalty < lowestPenalty)
            {
                bestMask = mask;
                lowestPenalty = penalty;
            }
            ApplyMask(mask); // XOR is self-inverse: restores the unmasked data
        }
        return bestMask;
    }

    private void DrawFunctionPatterns()
    {
        for (int index = 0; index < _size; index++)
        {
            SetFunctionModule(6, index, index % 2 == 0);
            SetFunctionModule(index, 6, index % 2 == 0);
        }

        DrawFinderPattern(3, 3);
        DrawFinderPattern(_size - 4, 3);
        DrawFinderPattern(3, _size - 4);

        int[] centers = QrSpecification.GetAlignmentPatternPositions(_version);
        int last = centers.Length - 1;
        for (int row = 0; row < centers.Length; row++)
        {
            for (int column = 0; column < centers.Length; column++)
            {
                bool overlapsFinder = (row == 0 && column == 0) || (row == 0 && column == last) || (row == last && column == 0);
                if (!overlapsFinder)
                    DrawAlignmentPattern(centers[row], centers[column]);
            }
        }

        DrawFormatBits(0); // reserves the area; redrawn with the real mask later
        DrawVersionInformation();
    }

    private void DrawFormatBits(int mask)
    {
        int data = QrSpecification.GetFormatBits(_errorCorrection) << 3 | mask;
        int remainder = data;
        for (int step = 0; step < 10; step++)
            remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        int bits = (data << 10 | remainder) ^ 0x5412;

        for (int index = 0; index <= 5; index++) SetFunctionModule(8, index, GetBit(bits, index));
        SetFunctionModule(8, 7, GetBit(bits, 6));
        SetFunctionModule(8, 8, GetBit(bits, 7));
        SetFunctionModule(7, 8, GetBit(bits, 8));
        for (int index = 9; index < 15; index++) SetFunctionModule(14 - index, 8, GetBit(bits, index));

        for (int index = 0; index < 8; index++) SetFunctionModule(_size - 1 - index, 8, GetBit(bits, index));
        for (int index = 8; index < 15; index++) SetFunctionModule(8, _size - 15 + index, GetBit(bits, index));
        SetFunctionModule(8, _size - 8, true); // the always-dark module
    }

    private void DrawVersionInformation()
    {
        if (_version < 7) return;
        int remainder = _version;
        for (int step = 0; step < 12; step++)
            remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
        int bits = _version << 12 | remainder;

        for (int index = 0; index < 18; index++)
        {
            bool dark = GetBit(bits, index);
            int near = _size - 11 + index % 3;
            int far = index / 3;
            SetFunctionModule(near, far, dark);
            SetFunctionModule(far, near, dark);
        }
    }

    private void DrawFinderPattern(int centerX, int centerY)
    {
        for (int deltaY = -4; deltaY <= 4; deltaY++)
        {
            for (int deltaX = -4; deltaX <= 4; deltaX++)
            {
                int distance = Math.Max(Math.Abs(deltaX), Math.Abs(deltaY));
                int column = centerX + deltaX;
                int row = centerY + deltaY;
                if (column >= 0 && column < _size && row >= 0 && row < _size)
                    SetFunctionModule(column, row, distance != 2 && distance != 4);
            }
        }
    }

    private void DrawAlignmentPattern(int centerX, int centerY)
    {
        for (int deltaY = -2; deltaY <= 2; deltaY++)
            for (int deltaX = -2; deltaX <= 2; deltaX++)
                SetFunctionModule(centerX + deltaX, centerY + deltaY, Math.Max(Math.Abs(deltaX), Math.Abs(deltaY)) != 1);
    }

    private void DrawCodewords(byte[] codewords)
    {
        int bitIndex = 0;
        int totalBits = codewords.Length * 8;
        for (int right = _size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5; // skip the vertical timing column
            for (int vertical = 0; vertical < _size; vertical++)
            {
                for (int columnOffset = 0; columnOffset < 2; columnOffset++)
                {
                    int column = right - columnOffset;
                    bool upward = ((right + 1) & 2) == 0;
                    int row = upward ? _size - 1 - vertical : vertical;
                    if (!_isFunctionModule[row, column] && bitIndex < totalBits)
                    {
                        _modules[row, column] = GetBit(codewords[bitIndex >> 3], 7 - (bitIndex & 7));
                        bitIndex++;
                    }
                    // Remainder bits (when bitIndex == totalBits) stay light, as the standard requires.
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (int row = 0; row < _size; row++)
        {
            for (int column = 0; column < _size; column++)
            {
                bool invert = mask switch
                {
                    0 => (column + row) % 2 == 0,
                    1 => row % 2 == 0,
                    2 => column % 3 == 0,
                    3 => (column + row) % 3 == 0,
                    4 => (column / 3 + row / 2) % 2 == 0,
                    5 => column * row % 2 + column * row % 3 == 0,
                    6 => (column * row % 2 + column * row % 3) % 2 == 0,
                    7 => ((column + row) % 2 + column * row % 3) % 2 == 0,
                    _ => throw new ArgumentOutOfRangeException(nameof(mask), mask, "Mask must be 0-7."),
                };
                if (invert && !_isFunctionModule[row, column])
                    _modules[row, column] = !_modules[row, column];
            }
        }
    }

    private void SetFunctionModule(int column, int row, bool dark)
    {
        _modules[row, column] = dark;
        _isFunctionModule[row, column] = true;
    }

    private static bool GetBit(int value, int bitIndex) => ((value >> bitIndex) & 1) != 0;
}
