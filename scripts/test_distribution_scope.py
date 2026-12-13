# SPDX-License-Identifier: GPL-3.0-only
"""Offline negative tests for the desktop packaging boundary. All fixtures are synthetic."""
import hashlib
import io
import json
import unittest
from zipfile import ZipFile

from distribution_scope import MODEL_ENTRIES, check_inference, check_sources


def archive(entries):
    output = io.BytesIO()
    with ZipFile(output, "w") as z:
        for key, value in entries.items():
            z.writestr(key, value)
    return output.getvalue()


class DistributionScope(unittest.TestCase):
    def test_source_media(self):
        blob = b"reviewed-art"
        key = "Resources/IconLibrary/demo.png"
        entries = {"LYPDF/build/reviewed-graphics.json": json.dumps({key: hashlib.sha256(blob).hexdigest()}),
                   "LYPDF/" + key: blob, "LYPDF/README.md": b"docs"}
        with ZipFile(io.BytesIO(archive(entries))) as z:
            self.assertEqual(check_sources(z), 1)
        for extra in ("src/ocr-source/sample.cs", "Resources/private.pdf", "Resources/input.dwg",
                      "Resources/extra.png", key, "Resources/input.txt", "Resources/checkpoint.pdparams",
                      "Resources/labels/items.json", "data/annotations-data/inputs.json",
                      "data/unknown", "data/sample.zip", "images/crop.jpg"):
            with self.subTest(extra=extra), ZipFile(io.BytesIO(archive(entries | {"LYPDF/" + extra: b"x"}))) as z:
                with self.assertRaises(ValueError):
                    check_sources(z)

    def test_screenshots_require_reviewed_path_and_content(self):
        key = "docs/assets/screenshots/lypdf-theme-light.jpg"
        data = b"synthetic"
        lock = {"LYPDF/build/reviewed-graphics.json": json.dumps({key: hashlib.sha256(data).hexdigest()})}
        with ZipFile(io.BytesIO(archive(lock | {"LYPDF/" + key: data}))) as z:
            self.assertEqual(check_sources(z), 1)
        for contents in ({}, {key: b"changed"}, {key: data, "docs/assets/screenshots/addition.jpg": data},
                         {key: data, "docs/assets/training/crop.png": data}):
            with self.subTest(names=list(contents)), ZipFile(io.BytesIO(archive(
                    lock | {"LYPDF/" + k: v for k, v in contents.items()}))) as z:
                with self.assertRaises(ValueError):
                    check_sources(z)

    def test_ocr_archive(self):
        entries = {n: b"x" for n in MODEL_ENTRIES}
        entries["dict.txt"] = b"a\n" * 18708
        self.assertEqual(check_inference(archive(entries))["entries"], 9)
        for change in ({"crop.png": b"x"}, {"dict.txt": b"example\n" * 18708}, {"dict.txt": b"z\n"}):
            with self.assertRaises(ValueError):
                check_inference(archive(entries | change))


if __name__ == "__main__":
    unittest.main()
