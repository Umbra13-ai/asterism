"""Packs PNG renders into one .ico (PNG-compressed entries, supported since Windows Vista).

Usage: python make_ico.py <folder with asterism-<size>.png> <output.ico>
"""
import struct
import sys
from pathlib import Path

# 30, 36 and 42 are the taskbar's icon size at 125 %, 150 % and 175 % display scaling: an exact frame avoids rescaling.
SIZES = [16, 20, 24, 30, 32, 36, 40, 42, 48, 64, 96, 128, 256]

folder, out = Path(sys.argv[1]), Path(sys.argv[2])
images = [(size, (folder / f"asterism-{size}.png").read_bytes()) for size in SIZES]

header = struct.pack("<HHH", 0, 1, len(images))
offset = len(header) + 16 * len(images)
entries, blobs = b"", b""
for size, data in images:
    dim = 0 if size >= 256 else size  # 0 means 256 in the ICO directory
    entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
    blobs += data
    offset += len(data)

out.write_bytes(header + entries + blobs)
print(f"wrote {out} with {len(images)} sizes, {out.stat().st_size} bytes")
