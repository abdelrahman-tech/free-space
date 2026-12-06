namespace FreeSpace.Domain.Qr;

/// <summary>QR error-correction level; the values index the specification tables (L, M, Q, H).</summary>
public enum QrErrorCorrection
{
    /// <summary>Recovers about 7 % of the codewords.</summary>
    Low = 0,

    /// <summary>Recovers about 15 % of the codewords.</summary>
    Medium = 1,

    /// <summary>Recovers about 25 % of the codewords.</summary>
    Quartile = 2,

    /// <summary>Recovers about 30 % of the codewords.</summary>
    High = 3,
}
