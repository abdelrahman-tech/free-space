using System.Text;
using FreeSpace.Domain.Qr;

// Emits one case per line: label<TAB>hexOfPayloadUtf8<TAB>version<TAB>mask<TAB>rows of 0/1 separated by '/'
string outputPath = args[0];
Random random = new(12345);
using StreamWriter writer = new(outputPath);
int caseNumber = 0;
foreach (QrErrorCorrection level in Enum.GetValues<QrErrorCorrection>())
{
    // lengths spanning every version boundary (capacity edges) plus a spread
    HashSet<int> lengths = [0, 1, 2, 10, 17, 25];
    for (int version = 1; version <= 40; version++)
    {
        int capacity = QrEncoder.GetByteCapacity(version, level);
        lengths.Add(capacity);
        lengths.Add(Math.Max(0, capacity - 1));
    }
    foreach (int length in lengths.OrderBy(l => l))
    {
        byte[] payload = new byte[length];
        for (int i = 0; i < length; i++) payload[i] = (byte)random.Next(0x20, 0x7F); // printable ASCII (decoders choke less)
        QrCodeMatrix matrix = QrEncoder.EncodeBytes(payload, level);
        StringBuilder rows = new();
        for (int y = 0; y < matrix.Size; y++)
        {
            for (int x = 0; x < matrix.Size; x++) rows.Append(matrix.IsDark(x, y) ? '1' : '0');
            if (y < matrix.Size - 1) rows.Append('/');
        }
        writer.WriteLine($"{level}-{length}\t{Encoding.ASCII.GetString(payload)}\t{matrix.Version}\t{matrix.Mask}\t{rows}");
        caseNumber++;
    }
}
Console.WriteLine($"wrote {caseNumber} cases");
