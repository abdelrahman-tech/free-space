namespace FreeSpace.Domain.Qr;

/// <summary>Reed–Solomon error correction over GF(2^8) with the QR primitive polynomial x^8+x^4+x^3+x^2+1 (0x11D).</summary>
internal static class ReedSolomon
{
    public const int MaximumDegree = 255;

    /// <summary>Multiplies two field elements (Russian-peasant method).</summary>
    public static byte Multiply(byte left, byte right)
    {
        int product = 0;
        for (int bit = 7; bit >= 0; bit--)
        {
            product = (product << 1) ^ ((product >> 7) * 0x11D);
            product ^= ((right >> bit) & 1) * left;
        }
        return (byte)product;
    }

    /// <summary>Coefficients (highest degree first, leading 1 omitted) of the generator polynomial of the given degree.</summary>
    public static byte[] ComputeDivisor(int degree)
    {
        if (degree < 1 || degree > MaximumDegree)
            throw new ArgumentOutOfRangeException(nameof(degree), degree, "Degree must be 1-255.");

        byte[] coefficients = new byte[degree];
        coefficients[degree - 1] = 1;
        byte root = 1;
        for (int round = 0; round < degree; round++)
        {
            for (int index = 0; index < degree; index++)
            {
                coefficients[index] = Multiply(coefficients[index], root);
                if (index + 1 < degree)
                    coefficients[index] ^= coefficients[index + 1];
            }
            root = Multiply(root, 0x02);
        }
        return coefficients;
    }

    /// <summary>The error-correction codewords: remainder of <paramref name="data"/>·x^n divided by the generator.</summary>
    public static byte[] ComputeRemainder(ReadOnlySpan<byte> data, byte[] divisor)
    {
        ArgumentNullException.ThrowIfNull(divisor);
        byte[] remainder = new byte[divisor.Length];
        foreach (byte dataByte in data)
        {
            byte factor = (byte)(dataByte ^ remainder[0]);
            Array.Copy(remainder, 1, remainder, 0, remainder.Length - 1);
            remainder[^1] = 0;
            for (int index = 0; index < remainder.Length; index++)
                remainder[index] ^= Multiply(divisor[index], factor);
        }
        return remainder;
    }
}
