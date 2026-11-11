using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Qr;

/// <summary>An immutable, finished QR symbol: a square grid of dark/light modules without the quiet zone.</summary>
public sealed class QrCodeMatrix
{
    private readonly bool[,] _modules;

    /// <param name="modules">Module grid indexed <c>[row, column]</c>; it is copied, so later changes to the array do not affect the matrix.</param>
    public QrCodeMatrix(int version, QrErrorCorrection errorCorrection, int mask, bool[,] modules)
    {
        Guard.InRange(version, QrSpecification.MinimumVersion, QrSpecification.MaximumVersion, nameof(version));
        if (!Enum.IsDefined(errorCorrection))
            throw new DomainValidationException(nameof(errorCorrection), "errorCorrection is not a known level.");
        Guard.InRange(mask, 0, 7, nameof(mask));
        Guard.NotNull(modules, nameof(modules));
        int expectedSize = QrSpecification.GetModuleCount(version);
        if (modules.GetLength(0) != expectedSize || modules.GetLength(1) != expectedSize)
            throw new DomainValidationException(nameof(modules), $"modules must be {expectedSize}x{expectedSize} for version {version}.");

        Version = version;
        ErrorCorrection = errorCorrection;
        Mask = mask;
        Size = expectedSize;
        _modules = (bool[,])modules.Clone();
    }

    public int Version { get; }

    public QrErrorCorrection ErrorCorrection { get; }

    public int Mask { get; }

    /// <summary>Modules per side (17 + 4 × version).</summary>
    public int Size { get; }

    /// <summary>True for a dark module; coordinates outside the symbol read as light (the quiet zone).</summary>
    public bool IsDark(int column, int row) => (uint)column < (uint)Size && (uint)row < (uint)Size && _modules[row, column];
}
