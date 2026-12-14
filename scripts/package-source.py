"""Create a source companion for a committed GPL desktop candidate."""

import argparse
import hashlib
import io
import json
from pathlib import Path, PurePosixPath
import subprocess
import zipfile

from distribution_scope import PACK, check_inference, check_sources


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
    parser.add_argument("--ocr-pack", type=Path, help="Locked SHX model, default artifacts/source-inputs/OcrPacks/ppocrv6-shx-small.lyocr")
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
    models = json.loads((root / "licenses/ocr-model-lock.json").read_text(encoding="utf-8-sig"))
    if len(models) != 1 or models[0]["Id"] != "ppocrv6-shx-small":
        parser.error("Expected the shared SHX OCR model lock.")
    model_path = PACK
    model = args.ocr_pack or root / "artifacts/source-inputs" / model_path
    if not model.is_file() or sha256(model) != models[0]["PackageSha256"].upper():
        parser.error("Supply --ocr-pack with the exact model from licenses/ocr-model-lock.json.")
    check_inference(model.read_bytes())
    native_commit = lock["native"]["sourceCommit"]
    with zipfile.ZipFile(args.native_archive) as native:
        # ZIP archives produced by git archive embed the full source commit in the ZIP comment.
        if native.comment.decode().strip() != native_commit or native.testzip() is not None:
            parser.error("The native source archive does not match the locked LYpdfium base commit.")

        for name, hashes in lock["native"]["archiveLineEndings"].items():
            raw = native.read("LYpdfium/" + name)
            if (hashlib.sha256(raw).hexdigest().upper() not in (hashes["crlf"], hashes["lf"]) or
                    hashlib.sha256(raw.replace(b"\r\n", b"\n")).hexdigest().upper() != hashes["lf"]):
                parser.error(f"Unexpected bytes in native archive: {name}")

    committed = git(root, "archive", "--format=zip", "--prefix=LYPDF/", revision)
    name = f"LYPDF-{legal['version']}-GPLv3-{revision[:12]}-source.zip"
    args.output.mkdir(parents=True, exist_ok=True)
    output = args.output / name
    source_members = {}
    with zipfile.ZipFile(io.BytesIO(committed)) as managed:
        check_sources(managed)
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
                f"third-party/{model_path}": model,
            }
            for target, source in extras.items():
                bundle.write(source, target)
            manifest = {
                "schemaVersion": 1,
                "version": legal["version"],
                "license": legal["spdx"],
                "revision": revision,
                "nativeBaseRevision": native_commit,
                "nativePatchHashes": (lock["native"]["annotationPatchSha256"]
                                      | lock["native"]["renderPatchSha256"]
                                      | lock["native"]["maintenancePatchSha256"]),
                "managedFiles": source_members,
                "sourceInputs": {target: sha256(source) for target, source in extras.items()},
            }
            bundle.writestr("SOURCE-REVISION.json", json.dumps(manifest, indent=2, sort_keys=True) + "\n")
    with zipfile.ZipFile(output) as bundle:
        if bundle.testzip() is not None:
            raise OSError("A source archive entry failed the CRC check.")
        with bundle.open(f"third-party/{model_path}") as packed:
            if hashlib.file_digest(packed, "sha256").hexdigest() != models[0]["PackageSha256"].lower():
                raise OSError("The model changed during packaging.")
    print(output.resolve())
    print(sha256(output))


if __name__ == "__main__":
    main()
