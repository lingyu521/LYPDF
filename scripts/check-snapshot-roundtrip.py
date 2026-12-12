# SPDX-License-Identifier: GPL-3.0-only
"""Create a synthetic atlas, or independently check one or more snapshot test runs."""
import argparse
import hashlib
import json
from pathlib import Path
import random
from statistics import median

import pymupdf as pdf


def generate(target):
    with pdf.open() as doc:
        for i in range(150):
            page = doc.new_page(width=610 + i % 3 * 90, height=800 + i % 5 * 60)
            page.insert_text((24, 38), f"Sheet {i + 1:03} / 150", fontsize=23)
            page.draw_rect((20 + i % 40, 150 + i % 69, 550 - i % 53, 750 - i % 137), width=2)
            page.draw_line((24, 150 + i * 3), (500, 752 - i * 4), width=3)
            page.add_text_annot((66, 94), f"Annotation {i + 1}")
        doc.embfile_add("payload.bin", random.Random(151).randbytes(100 * 1024 * 1024))
        with target.open("xb") as output:
            output.write(doc.tobytes())


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest().upper()


def observe(path):
    with pdf.open(path) as doc:
        if len(doc) != 150 or doc.embfile_names() != ["payload.bin"]:
            raise ValueError(f"{path} has missing pages or attachments")
        pages = []
        for page in doc:
            annotations = [(item.type[0], item.info["content"]) for item in page.annots()]
            if annotations != [(0, f"Annotation {page.number + 1}")]:
                raise ValueError(f"{path} page {page.number + 1} annotation mismatch")
            image = page.get_pixmap(matrix=pdf.Matrix(.25, .25))
            pages.append((page.rotation, page.get_text(), hashlib.sha256(image.samples).digest()))
        return pages, hashlib.sha256(doc.embfile_get(0)).hexdigest()


def compare(fixture, directories):
    before, attachment = observe(fixture)
    source_hash = sha256(fixture)
    reference = None
    grouped = {}
    for folder in directories:
        result = json.loads((folder / "snapshot-memory.json").read_text(encoding="utf-8-sig"))
        copy = folder / "roundtrip.pdf"
        if result["inputSha256"] != source_hash or result["outputSha256"] != sha256(copy):
            raise ValueError(f"{folder} is not bound to the supplied files")
        pages, after_attachment = observe(copy)
        if after_attachment != attachment or pages[75][:2] != (90, before[75][1]):
            raise ValueError(f"{folder} failed the attachment or page rotation check")
        for i, page in enumerate(pages):
            if i != 75 and page != before[i]:
                raise ValueError(f"{folder} unexpected difference on page {i + 1}")
        pair = pages, result["thumbnailHashes"]
        if reference is not None and pair != reference:
            raise ValueError(f"{folder} renderings differ from the first run")
        reference = pair
        grouped.setdefault((result["mode"], result["coreSha256"]), []).append(result)
    for (mode, core), runs in grouped.items():
        print(json.dumps(dict(mode=mode, coreSha256=core, count=len(runs), attachmentSha256=attachment,
                              medians={k: median(r[k] for r in runs) for k in ("allocated", "peak", "elapsedMs")})))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", type=Path)
    parser.add_argument("runs", nargs="*", type=Path, help="test-pdf-snapshot-memory.ps1 evidence directories")
    args = parser.parse_args()
    if args.runs:
        compare(args.fixture, args.runs)
    else:
        generate(args.fixture)
