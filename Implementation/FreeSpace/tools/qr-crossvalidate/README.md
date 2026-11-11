# QR cross-validation

Proves that `FreeSpace.Domain.Qr` produces symbols that a **third-party decoder** reads back byte-for-byte.
It covers every version (1-40) x every error-correction level at `capacity` and `capacity - 1` bytes.

```bash
dotnet run --project tools/qr-crossvalidate -c Release -- /tmp/qr-cases.tsv
pip install zxing-cpp numpy
python3 tools/qr-crossvalidate/decode_zxing.py /tmp/qr-cases.tsv     # expect: 341/341 decoded OK
```

Last run: **341/341 decoded OK** (zxing-cpp). OpenCV's `QRCodeDetector` fails on ~100 large symbols with an empty result;
zxing-cpp decodes all of them, so those were detector limits, not encoder faults.
`FreeSpace.Domain.Tests/Qr/QrMatrixReader.cs` is a second, spec-derived reader that runs in every unit-test pass.
