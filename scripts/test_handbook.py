# SPDX-License-Identifier: GPL-3.0-only
"""Exercise the handbook checks on an isolated copy, without Git or user documents."""
from contextlib import contextmanager
from pathlib import Path
import re
import shutil
import tempfile
import unittest

from handbook import ICON, LINK, ROOT, STATES, read, stamp, validate


class HandbookTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        cls.root = Path(temp.name).resolve()
        docs = ROOT / "docs"
        records = [docs / name for name in ("MASTER.md", "STATUS.md", "CHANGELOG.md")]
        records += [p for d in ("evidence", "standards", "specifications") for p in (docs / d).glob("*.md")]
        records.append(ROOT / "examples/README.md")
        paths = {ROOT / f for f in (ICON, "build/reviewed-graphics.json", "build/LYPDF.AssemblyVersion.cs",
                                   "licenses/release-license.json", "docs/adr/README.md")}
        for record in records:
            paths.add(record)
            for _, ref in LINK.findall(read(record)):
                path = (record.parent / ref).resolve()
                if not path.is_relative_to(ROOT):
                    raise ValueError("References must stay in the source tree")
                if path.is_file():
                    paths.add(path)
                elif path.is_dir():
                    (cls.root / path.relative_to(ROOT)).mkdir(parents=True, exist_ok=True)
        for path in paths:
            dest = cls.root / path.relative_to(ROOT)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, dest)
        cls.revision, cls.version, _ = stamp(read(docs / "MASTER.md"), "MASTER")
        status = read(docs / "STATUS.md")
        proof = re.search(r"^\| VIEW-01 \|.*?\((evidence/R\d+\.md)\)", status, re.M)
        cls.evidence = "docs/" + proof[1]

    @contextmanager
    def altered(self, name, before, after):
        path = self.root / name
        original = path.read_bytes()
        self.assertIn(before, read(path))
        try:
            path.write_text(read(path).replace(before, after, 1), encoding="utf-8")
            yield
        finally:
            path.write_bytes(original)

    def reject(self, path, before, after, reason):
        with self.altered(path, before, after):
            with self.assertRaisesRegex(ValueError, reason):
                validate(self.root)

    def test_clean_copy_and_deterministic_render(self):
        self.assertFalse((self.root / ".git").exists())
        result = validate(self.root)
        self.assertFalse(result["localHtmlVerified"])
        self.assertGreater(result["modules"], 0)
        self.assertGreater(result["requirements"], result["modules"])
        with self.assertRaisesRegex(ValueError, "Missing or stale"):
            validate(self.root, require_html=True)
        html = self.root / "docs/MASTER.html"
        try:
            validate(self.root, write=True)
            self.assertEqual(validate(self.root, require_html=True)["htmlSha256"], result["htmlSha256"])
            with self.altered("docs/MASTER.html", "</html>", "<!-- drift --></html>"):
                with self.assertRaisesRegex(ValueError, "Missing or stale"):
                    validate(self.root)
        finally:
            html.unlink(missing_ok=True)

    def test_duplicate_id(self):
        self.reject("docs/MASTER.md", "| PERF-01 |", "| VIEW-01 |", "duplicate ID")

    def test_missing_status(self):
        self.reject("docs/STATUS.md", "| VIEW-01 |", "| LOST-99 |", "missing status")

    def test_missing_specification(self):
        self.reject("docs/specifications/reading.md", "| VIEW-01 |", "| LOST-99 |", "ID mismatch")

    def test_nonexistent_symbol_even_when_file_exists(self):
        self.reject("docs/specifications/reading.md", "[CancelPageRenderWork]", "[NoSuchSymbol]", "symbol")

    def test_bad_test_reference(self):
        self.reject("docs/specifications/reading.md", "[test-tab-memory]", "[wrong-test]", "invalid test")

    def test_wrong_decision(self):
        self.reject("docs/specifications/reading.md", "[ADR-0025]", "[ADR-9999]", "unindexed ADR")

    def test_wrong_evidence_level(self):
        status = read(self.root / "docs/STATUS.md")
        row = re.search(r"^\| VIEW-01 \|.*$", status, re.M)[0]
        # Multiple statuses may legitimately expect the same kind of evidence.
        current = row.split("|")[3]
        wrong = next(state for state in ("待联验", "本机实测") if STATES[state] != STATES[current.strip()])
        self.reject("docs/STATUS.md", row, row.replace(current, f" {wrong} ", 1), "evidence level")

    def test_missing_evidence(self):
        self.reject(self.evidence, "| VIEW-01 |", "| LOST-99 |", "matching evidence")

    def test_incorrect_example_entry(self):
        self.reject("examples/README.md", "test-page-history.ps1", "test-annotation-flatten.ps1", "example differs")

    def test_removed_evidence_index(self):
        rev = Path(self.evidence).stem
        self.reject("docs/evidence/README.md", f"[{rev}]", "[unindexed]", "Unindexed evidence")

    def test_mismatched_revision(self):
        self.reject("docs/STATUS.md", f"修订 {self.revision}", "修订 R99999", "revision mismatch")

    def test_product_version(self):
        self.reject("build/LYPDF.AssemblyVersion.cs", self.version, "99.0.0-beta.99", "version mismatch")

    def test_external_path(self):
        self.reject("docs/MASTER.md", "(STATUS.md)", "(../../outside.md)", "external target")

    def test_private_material(self):
        self.reject("docs/MASTER.md", "# LYPDF", "# LYPDF " + "Z" + ":/private/input", "private path")

    def test_untracked_file(self):
        files = [p for p in self.root.rglob("*") if p.is_file() and p.name != "test-tab-memory.ps1"]
        with self.assertRaisesRegex(ValueError, "untracked input"):
            validate(self.root, files)


if __name__ == "__main__":
    unittest.main(verbosity=2)
