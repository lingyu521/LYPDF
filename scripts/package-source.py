"""Create a source companion for a committed GPL desktop candidate."""

import argparse
import hashlib
import io
import json
from pathlib import Path, PurePosixPath
import subprocess
import zipfile


def git(root: Path, *args: str) -> bytes:
    return subprocess.check_output(["git", "-C", str(root), *args])


def sha256(path: Path) -> str:
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest().upper()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--native-archive", type=Path, required=True)
    parser.add_argument("--native-build-args", type=Path, required=True)
    parser.add_argument("--nuget-origins", type=Path, required=True)
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    revision = git(root, "rev-parse", "HEAD").decode().strip()
    if git(root, "status", "--porcelain"):
        parser.error("Commit the candidate before creating a source companion.")

    lock = json.loads((root / "build-inputs.lock.json").read_text(encoding="utf-8-sig"))
    legal = json.loads((root / "licenses/release-license.json").read_text(encoding="utf-8-sig"))
    if legal["spdx"] != "GPL-3.0-only" or sha256(root / "LICENSE") != legal["licenseSha256"]:
        parser.error("The release must use the complete, official GPLv3 text.")
    catalog_path = root / "src/PdfViewer.Localization/PdfViewer.Localization.Resources.catalog.json"
    catalog = json.loads(catalog_path.read_text(encoding="utf-8-sig"))
    keys = {item["key"] for item in catalog}
    if len(keys) != len(catalog) or any(
        item["key"] != "S_" + hashlib.sha256(item["zhCN"].encode()).hexdigest()[:12] for item in catalog
    ):
        parser.error("The bilingual catalog contains invalid or duplicate source keys.")
    native_commit = lock["native"]["sourceCommit"]
    with zipfile.ZipFile(args.native_archive) as native:
        # ZIP archives produced by git archive embed the full source commit in the ZIP comment.
        if native.comment.decode().strip() != native_commit or native.testzip() is not None:
            parser.error("The native source archive does not match the locked LYpdfium base commit.")

    committed = git(root, "archive", "--format=zip", "--prefix=LYPDF/", revision)
    name = f"LYPDF-{legal['version']}-GPLv3-{revision[:12]}-source.zip"
    args.output.mkdir(parents=True, exist_ok=True)
    output = args.output / name
    source_members = {}
    with zipfile.ZipFile(io.BytesIO(committed)) as managed:
        with zipfile.ZipFile(output, "x", compression=zipfile.ZIP_DEFLATED) as bundle:
            for entry in managed.infolist():
                if entry.is_dir():
                    continue
                name = PurePosixPath(entry.filename)
                relative = name.relative_to("LYPDF").as_posix()
                code = managed.read(entry)
                source_members[relative] = hashlib.sha256(code).hexdigest().upper()
                bundle.writestr(entry, code)
            extras = {
                f"native/LYpdfium-{native_commit[:12]}.zip": args.native_archive,
                "native/args.gn": args.native_build_args,
                "third-party/nuget-source-origins.json": args.nuget_origins,
            }
            for target, source in extras.items():
                bundle.write(source, target)
            manifest = {
                "schemaVersion": 1,
                "version": legal["version"],
                "license": legal["spdx"],
                "revision": revision,
                "nativeBaseRevision": native_commit,
                "nativePatchHashes": lock["native"]["annotationPatchSha256"] | lock["native"]["renderPatchSha256"],
                "managedFiles": source_members,
                "sourceInputs": {target: sha256(source) for target, source in extras.items()},
            }
            bundle.writestr("SOURCE-REVISION.json", json.dumps(manifest, indent=2, sort_keys=True) + "\n")
    with zipfile.ZipFile(output) as bundle:
        if bundle.testzip() is not None:
            raise OSError("A source archive entry failed the CRC check.")
    print(output.resolve())
    print(sha256(output))


if __name__ == "__main__":
    main()
