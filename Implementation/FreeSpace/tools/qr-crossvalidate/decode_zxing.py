import sys, numpy as np, zxingcpp
from collections import defaultdict
failures = []
total = 0
by_version_level = defaultdict(lambda: [0, 0])
by_mask = defaultdict(lambda: [0, 0])
for line in open(sys.argv[1], encoding="utf-8"):
    line = line.rstrip("\n")
    label, payload, version, mask, rows = line.split("\t")
    grid = np.array([[int(c) for c in r] for r in rows.split("/")], dtype=np.uint8)
    size = grid.shape[0]; scale = 6; quiet = 4
    image = np.full(((size + 2 * quiet) * scale,) * 2, 255, dtype=np.uint8)
    for y in range(size):
        for x in range(size):
            if grid[y, x]:
                image[(y + quiet) * scale:(y + quiet + 1) * scale, (x + quiet) * scale:(x + quiet + 1) * scale] = 0
    total += 1
    results = zxingcpp.read_barcodes(image)
    text = results[0].text if results else None
    # payload may be empty string -> zxing may return none; treat length-0 separately
    ok = (text == payload) if payload != "" else (text in (None, ""))
    level = label.split("-")[0]
    by_version_level[(int(version), level)][0 if ok else 1] += 1
    by_mask[int(mask)][0 if ok else 1] += 1
    if not ok:
        failures.append((label, int(version), int(mask), len(payload), None if text is None else text[:20]))
print(f"{total - len(failures)}/{total} decoded OK")
print("by mask [ok, fail]:", dict(sorted(by_mask.items())))
bad = {k: v for k, v in by_version_level.items() if v[1]}
print("version/level with failures:", dict(sorted(bad.items())))
for failure in failures[:30]:
    print("FAIL", failure)
