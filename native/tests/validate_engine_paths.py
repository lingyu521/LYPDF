# SPDX-License-Identifier: GPL-3.0-only
"""Compare two LYpdfium directories with synthetic inputs in separate processes."""
import argparse
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def require(value, detail):
    if not value:
        raise ValueError(detail)


def document(stream, fields=()):
    widgets = " ".join(f"{i} 0 R" for i in range(5, 5 + len(fields)))
    objects = [
        "<</Type/Catalog/Pages 2 0 R>>",
        "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        f"<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<<>>/Annots[{widgets}]/Contents 4 0 R>>",
        f"<</Length {len(stream)}>>\nstream\n{stream}\nendstream",
        *fields,
    ]
    data = bytearray(b"%PDF-1.7\n")
    offsets = ["0000000000 65535 f \n"]
    for index, obj in enumerate(objects, 1):
        offsets.append(f"{len(data):010d} 00000 n \n")
        data.extend(f"{index} 0 obj\n{obj}\nendobj\n".encode("ascii"))
    n = len(offsets)
    data.extend((f"xref\n0 {n}\n" + "".join(offsets) +
                 f"trailer\n<</Size {n}/Root 1 0 R>>\nstartxref\n{len(data)}\n%%EOF\n").encode("ascii"))
    return bytes(data)


def drawing():
    style = ".7 .2 .1 rg .1 .4 .9 RG 2 w 1 J 1 j 1 0 0 1 2 3 cm"
    def stroke(y, prefix=style):
        return f"q {prefix} 01 {y} m 55 {y} l 75 {y}.25 l 110 {y} l S Q\n"

    # Repeated styles, interrupted runs, parent transform, clipping, nested
    # saves, different colours, prefix ending inside a longer token, and pauses.
    return (stroke(8) + stroke(14) + "q 1 0 0 1 10 5 cm\n" +
            stroke(20) + stroke(26) + "Q\n" + stroke(32) +
            "q 0 0 40 200 re W n\n" + stroke(38) + stroke(44) + "Q\n" +
            stroke(50, style.replace(".9", ".3")) + stroke(56) +
            stroke(62, style + "X") + stroke(68) +
            "1 0 0 1 15 0 cm\n" + stroke(74) +
            f"q {style} 2 w 12 27 70 6 re B Q\n" + stroke(80) +
            "q 1 0 0 RG -3 +12 m .75 21 l 0000031 42 l 00000088 75 l S Q\n" +
            "".join(stroke(90 + i % 170) for i in range(320)))


def run(directory, candidate):
    handle = c.c_void_p
    integer = c.c_int
    with os.add_dll_directory(str(directory)):
        lib = c.WinDLL(str(directory / "LYpdfium.dll"))

        def bind(name, result, *args):
            fn = getattr(lib, name)
            fn.argtypes = args
            fn.restype = result
            return fn

        load = bind("FPDF_LoadMemDocument", handle, handle, integer, c.c_char_p)
        close = bind("FPDF_CloseDocument", None, handle)
        page_at = bind("FPDF_LoadPage", handle, handle, integer)
        close_page = bind("FPDF_ClosePage", None, handle)
        count = bind("FPDFPage_CountObjects", integer, handle)
        make_bitmap = bind("FPDFBitmap_Create", handle, integer, integer, integer)
        release = bind("FPDFBitmap_Destroy", None, handle)
        clear = bind("FPDFBitmap_FillRect", integer, handle, integer, integer, integer, integer, c.c_uint)
        render = bind("FPDF_RenderPageBitmap", None, handle, handle, *([integer] * 6))
        buffer = bind("FPDFBitmap_GetBuffer", handle, handle)
        stride = bind("FPDFBitmap_GetStride", integer, handle)
        at = bind("FPDF_GetSignatureObject", handle, handle, integer)
        number = bind("FPDF_GetSignatureCount", integer, handle)
        if candidate:
            batch = bind("FPDF_GetLypdfSignatureObjects", integer, handle, c.POINTER(handle), integer)

        def inventory():
            shared = "/Subtype/Widget/FT/Sig/Rect[0 0 1 1]"
            fields = [f"<<{shared}/V <</Contents(One)>>>>",
                      f"<<{shared}/V <</Contents(Two)>>>>", f"<<{shared}>>"]
            for group, expected in [(fields, 2), ([], 0), ([f"<<{shared}/Parent 5 0 R>>"], -1)]:
                data = document("", group)
                doc = load(data, len(data), None)
                require(doc, "open inventory")
                try:
                    require(number(doc) == expected, "reference count")
                    if not candidate:
                        continue
                    dest = (handle * 3)(1, 2, 3)
                    require(batch(doc, None, 0) == expected, "count")
                    require(batch(None, dest, 2) == -1 and batch(doc, dest, -1) == -1, "bad arguments")
                    require(batch(doc, dest, 1) == expected and list(dest) == [1, 2, 3], "partial write")
                    require(batch(doc, dest, 2) == expected, "capacity")
                    if expected > 0:
                        require(dest[:2] == [at(doc, 0), at(doc, 1)] and all(dest[:2]), "order")
                        require(dest[2] == 3, "overrun")
                    else:
                        require(list(dest) == [1, 2, 3], "output on error or empty")
                finally:
                    close(doc)

        bind("FPDF_InitLibrary", None)()
        try:
            inventory()
            data = document(drawing())
            doc = load(data, len(data), None)
            require(doc, "open drawing")
            try:
                page = page_at(doc, 0)
                require(page, "load drawing")
                try:
                    objects = count(page)
                    require(objects > 320, "path object count")
                    result = {"objects": objects, "pixels": []}
                    for turn in range(4):
                        bitmap = make_bitmap(600, 600, 1)
                        require(bitmap, "create bitmap")
                        try:
                            clear(bitmap, 0, 0, 600, 600, 0xffffffff)
                            render(bitmap, page, 0, 0, 600, 600, turn, 0)
                            pixels = c.string_at(buffer(bitmap), 600 * stride(bitmap))
                            require(min(pixels) < 128, "empty rendering")
                            result["pixels"].append(hashlib.sha256(pixels).hexdigest())
                        finally:
                            release(bitmap)
                    return result
                finally:
                    close_page(page)
            finally:
                close(doc)
        finally:
            bind("FPDF_DestroyLibrary", None)()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", required=True, type=Path)
    parser.add_argument("--runtime", required=True, type=Path)
    parser.add_argument("--child", choices=["baseline", "runtime"], help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.child:
        print(json.dumps(run(getattr(args, args.child).resolve(), args.child == "runtime")))
        return
    results = [json.loads(subprocess.check_output(
        [sys.executable, "-B", __file__, *sys.argv[1:], "--child", channel]))
        for channel in ("baseline", "runtime")]
    require(results[0] == results[1], "drawing changed")
    print(json.dumps({"inventory": "passed", "drawing": results[1]}))


if __name__ == "__main__":
    main()
