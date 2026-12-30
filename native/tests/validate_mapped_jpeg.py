# SPDX-License-Identifier: GPL-3.0-only
"""Offline Windows regression for DCTDecode streams backed by a read-only view."""
import argparse
import ctypes as c
import hashlib
import json
import msvcrt
import os
from pathlib import Path
import tempfile


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def jpeg():
    # Two 8x8 grayscale blocks, levels 64 and 192. Only DC coefficients.
    def segment(marker, data):
        return bytes([255, marker]) + (len(data) + 2).to_bytes(2, "big") + data

    tables = (b"\x00\x00\x02" + bytes(14) + b"\x07\x08" +
              b"\x10\x01" + bytes(15) + b"\x00")
    scan = int("00" "0111111" "0" "01" "10000000" "0" "111", 2).to_bytes(3, "big")
    return (b"\xff\xd8" + segment(0xdb, b"\x00" + bytes([8]) * 64) +
            segment(0xc0, bytes.fromhex("08 0008 0010 01 01 11 00")) +
            segment(0xc4, tables) + segment(0xda, bytes.fromhex("01 01 00 00 3f 00")) +
            scan + b"\xff\xd9")


def pdf(image):
    def stream(data, extra=b""):
        return (b"<<" + extra + b"/Length " + str(len(data)).encode() +
                b">>\nstream\n" + data + b"\nendstream")

    objects = [
        b"<</Type/Catalog/Pages 2 0 R>>",
        b"<</Type/Pages/Kids[3 0 R]/Count 1>>",
        b"<</Type/Page/Parent 2 0 R/MediaBox[0 0 16 8]/Contents 4 0 R"
        b"/Resources<</XObject<</Im 5 0 R>>>>>>",
        stream(b"q 16 0 0 8 0 0 cm /Im Do Q"),
        stream(image, b"/Type/XObject/Subtype/Image/Width 16/Height 8"
               b"/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/DCTDecode"),
    ]
    data = bytearray(b"%PDF-1.7\n")
    offsets = ["0000000000 65535 f \n"]
    for i, obj in enumerate(objects, 1):
        offsets.append(f"{len(data):010d} 00000 n \n")
        data.extend(f"{i} 0 obj\n".encode() + obj + b"\nendobj\n")
    return bytes(data) + ("xref\n0 6\n" + "".join(offsets) +
                          f"trailer\n<</Size 6/Root 1 0 R>>\nstartxref\n{len(data)}\n%%EOF\n").encode()


def run(directory, reference_only):
    path = directory / "LYpdfium.dll"
    with os.add_dll_directory(str(directory)):
        lib = c.WinDLL(str(path))
    ptr, integer = c.c_void_p, c.c_int

    def bind(name, result, *args):
        fn = getattr(lib, "FPDF" + name)
        fn.argtypes, fn.restype = args, result
        return fn

    load = bind("_LoadMemDocument", ptr, ptr, integer, ptr)
    mapped = bind("_LYLoadMappedDocument", ptr, ptr, integer, ptr)
    page_at = bind("_LoadPage", ptr, ptr, integer)
    close_page = bind("_ClosePage", None, ptr)
    close = bind("_CloseDocument", None, ptr)
    make = bind("Bitmap_Create", ptr, integer, integer, integer)
    clear = bind("Bitmap_FillRect", integer, ptr, integer, integer, integer, integer, c.c_uint)
    draw = bind("_RenderPageBitmap", None, ptr, ptr, *([integer] * 6))
    buffer = bind("Bitmap_GetBuffer", ptr, ptr)
    stride = bind("Bitmap_GetStride", integer, ptr)
    free = bind("Bitmap_Destroy", None, ptr)

    def render(doc):
        require(doc, "open document")
        try:
            page = page_at(doc, 0)
            require(page, "load page")
            try:
                frames = []
                for turn in range(4):
                    w, h = (8, 16) if turn % 2 else (16, 8)
                    bmp = make(w, h, 1)
                    require(bmp, "create bitmap")
                    try:
                        clear(bmp, 0, 0, w, h, 0xffffffff)
                        draw(bmp, page, 0, 0, w, h, turn, 0)
                        require(stride(bmp) == 4 * w, "unexpected stride")
                        pixels = c.string_at(buffer(bmp), 4 * w * h)
                        if not turn:
                            require(pixels[4 * (4 * w + 4)] == 64 and
                                    pixels[4 * (4 * w + 12)] == 192, "wrong grayscale levels")
                        frames.append(hashlib.sha256(pixels).hexdigest())
                    finally:
                        free(bmp)
                require(len(set(frames)) == 4, "empty or unrotated image")
                return frames
            finally:
                close_page(page)
        finally:
            close(doc)

    bind("_InitLibrary", None)()
    try:
        image = jpeg()
        data = pdf(image)
        source = c.create_string_buffer(data)
        expected = render(load(source, len(data), None))
        require(source.raw[:-1] == data, "changed memory input")
        runs = []
        if not reference_only:
            # JFIF moves the height field to the supported repair offset 94.
            jfif = bytes.fromhex("ffe0 0010 4a46494600 0101 00 0001 0001 0000")
            tagged = image[:2] + jfif + image[2:]
            require(tagged[94:98] == bytes.fromhex("0008 0010"), "unexpected SOF")
            bad_height = tagged[:94] + b"\xff\xff" + tagged[96:]
            for label, payload in [("normal", image), ("damaged-end", image[:-2] + b"\x00\x00"),
                                   ("bad-height", bad_height), ("both", bad_height[:-2] + b"\x00\x00")]:
                original = pdf(payload)
                borrowed = c.create_string_buffer(original)
                require(render(load(borrowed, len(original), None)) == expected, label + " memory pixels")
                require(borrowed.raw[:-1] == original, label + " changed borrowed bytes")
                with tempfile.TemporaryFile() as f:
                    f.write(original)
                    f.flush()
                    for _ in range(2):
                        require(render(mapped(msvcrt.get_osfhandle(f.fileno()), len(original), None))
                                == expected, label + " pixel mismatch")
                        f.seek(0)
                        require(f.read() == original, label + " changed snapshot")
                    runs.append(label)
        return dict(dll=hashlib.sha256(path.read_bytes()).hexdigest(), frames=expected,
                    mapped=runs, mappedFrames=8 * len(runs))
    finally:
        bind("_DestroyLibrary", None)()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--reference-only", action="store_true",
                        help="Only render an intact memory reference on the old runtime.")
    opts = parser.parse_args()
    print(json.dumps(run(opts.runtime.resolve(), opts.reference_only)))
