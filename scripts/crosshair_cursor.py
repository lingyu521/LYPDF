# SPDX-License-Identifier: GPL-3.0-only
"""Add or verify the transparent native cursor used by the colored CAD overlay."""
import argparse
import struct
from pathlib import Path

RESOURCE = Path(__file__).resolve().parents[1] / "src/LYPDF.Cursors/Cursors.res"
IMAGE_ID, GROUP_ID = 401, 4105


def record(kind, identifier, data):
    header = struct.pack("<II4HIHHII", len(data), 32, 0xffff, kind, 0xffff, identifier,
                         0, 0x1030, 0, 0, 0)
    return header + data + bytes(-len(data) % 4)


def cursor():
    # Transparent BGRA and an all-ones AND mask remain invisible on monochrome
    # fallbacks. The two viewports draw their own color-matched reticles.
    n = 32
    pixels = bytes(n * n * 4) + b"\xff" * (n * n // 8)
    dib = struct.pack("<IIiHH6I", 40, n, n * 2, 1, 32, 0, len(pixels), 0, 0, 0, 0)
    image = struct.pack("<HH", n // 2, n // 2) + dib + pixels
    group = struct.pack("<7HIH", 0, 2, 1, n, n * 2, 1, 32, len(image), IMAGE_ID)
    return record(1, IMAGE_ID, image) + record(12, GROUP_ID, group)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--add", action="store_true", help="append only if both identifiers are unused")
    args = parser.parse_args()
    source, extra = RESOURCE.read_bytes(), cursor()
    if not source.endswith(extra):
        if not args.add:
            parser.error("CAD cursor 4105 is missing or has changed")
        pos = 0
        while pos < len(source):
            size, header, _, kind, _, identifier = struct.unpack_from("<II4H", source, pos)
            if header < 32 or (kind, identifier) in {(1, IMAGE_ID), (12, GROUP_ID)}:
                parser.error("unexpected resource header or cursor ID already in use")
            pos += (header + size + 3) & ~3
        if pos != len(source):
            parser.error("incomplete input resource")
        with RESOURCE.open("ab") as output:
            output.write(extra)
    print("CAD cursor 4105 verified")


if __name__ == "__main__":
    main()
