"""Build font collections and OCR packs from individually verified source assets."""
import argparse
from io import BytesIO
from hashlib import sha256
from pathlib import Path
import json
import os
import subprocess
from tempfile import NamedTemporaryFile
from zipfile import ZipFile, ZIP_STORED, ZipInfo

ROOT = Path(__file__).resolve().parents[1]


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def json_bytes(value):
    return (json.dumps(value, indent=2, ensure_ascii=False) + "\n").encode("utf-8")


def verify(data, expected, name):
    actual = sha256(data).hexdigest()
    if actual.lower() != expected.lower():
        raise ValueError(f"{name}: expected {expected}, got {actual}")
    return data


def prepare_fonts(inputs):
    from fontTools.ttLib import TTCollection, TTFont

    fonts = ROOT / "Resources" / "Fonts"
    destination = inputs / "fonts"
    sarasa = read_json(fonts / "font-package.json")
    archive = destination / "SarasaFixedSC-TTF-1.0.42.7z"
    verify(archive.read_bytes(), sarasa["SourceArchiveSha256"], archive.name)
    sarasa_files = {}
    for face in sarasa["Faces"]:
        name = face["File"]
        face_data = subprocess.check_output(["tar.exe", "-xOf", str(archive), name])
        face_path = destination / name
        face_path.write_bytes(verify(face_data, face["Sha256"], name))
        sarasa_files[name] = face_path

    out = destination / sarasa["File"]
    collection = TTCollection()
    collection.fonts = [TTFont(path, recalcTimestamp=False) for path in sarasa_files.values()]
    try:
        for face in collection.fonts:
            face["name"]
        collection.save(out)
    finally:
        collection.close()
    verify(out.read_bytes(), sarasa["Sha256"], out.name)
    print("Verified", out)


def add_entry(zip_file, name, data):
    entry = ZipInfo(name, (2020, 1, 1, 0, 0, 0))
    entry.compress_type = ZIP_STORED
    entry.create_system = 3
    entry.external_attr = 0o100644 << 16
    zip_file.writestr(entry, data)


def prepare_trained_ocr(pack, lock):
    source = pack.read_bytes()
    if sha256(source).hexdigest() == lock["PackageSha256"]:
        print("Verified", pack)
        return
    verify(source, lock["SourcePackageSha256"], pack.name)

    with ZipFile(BytesIO(source)) as original:
        old = json.loads(original.read("manifest.json"))
        if (old["Id"], old["Version"]) != (lock["Id"], lock["Version"]):
            raise ValueError(f"{pack.name}: unexpected model identity")
        provenance = json.loads(original.read("training-provenance.json"))
        # Release metadata retains model lineage and upstream notices. Internal
        # training paths, reports, and corpus details stay in the original export.
        published_provenance = {
            "method": "Fine-tuned PP-OCRv6 recognition model for engineering drawings with SHX text.",
            **{name: provenance[name] for name in (
                "base_id", "base_version", "base_manifest_sha256", "base_package_sha256",
                "replaced", "inherited_sources",
            )},
        }
        files = {}
        for row in old["Files"]:
            name = row["Name"]
            raw = original.read(name)
            if len(raw) != row["Size"]:
                raise ValueError(f"{pack.name}/{name}: unexpected length {len(raw)}")
            files[name] = verify(raw, row["Sha256"], f"{pack.name}/{name}")
        files["training-provenance.json"] = json_bytes(published_provenance)
        manifest = {
            **{name: old[name] for name in ("Id", "Version", "Adapter", "Platform", "Runtime", "Parameters")},
            "ModelName": "PaddleOCR LY Fine-Tuned Edition",
            "Files": [
                {"Name": name, "Size": len(raw), "Sha256": sha256(raw).hexdigest()}
                for name, raw in files.items()
            ],
            "Training": {"ProvenanceFile": "training-provenance.json"},
            "Preprocessing": old["Preprocessing"],
        }
        manifest_bytes = json_bytes(manifest)

    verify(manifest_bytes, lock["ManifestSha256"], f"{pack.name}/manifest.json")
    archive = BytesIO()
    # Store entries so output bytes are independent of the installed zlib version.
    with ZipFile(archive, "w") as output:
        for name, raw in {"manifest.json": manifest_bytes, **files}.items():
            add_entry(output, name, raw)
    snapshot = verify(archive.getvalue(), lock["PackageSha256"], pack.name)

    with NamedTemporaryFile(dir=pack.parent, prefix=pack.name + ".", suffix=".tmp", delete=False) as pending:
        pending_path = Path(pending.name)
    try:
        with pending_path.open("wb") as pending:
            pending.write(snapshot)
            pending.flush()
            os.fsync(pending.fileno())
        pending_path.replace(pack)
    finally:
        pending_path.unlink(missing_ok=True)
    print("Verified and repacked", pack)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, required=True, help="Directory containing pinned raw fonts and OCR models.")
    parser.add_argument(
        "--repack-trained-ocr", action="store_true",
        help="Verify or repack the pinned trained OCR export without rebuilding other source assets.",
    )
    options = parser.parse_args()
    (lock,) = read_json(ROOT / "licenses/ocr-model-lock.json")
    pack = options.inputs / "OcrPacks" / (lock["Id"] + ".lyocr")
    if options.repack_trained_ocr:
        prepare_trained_ocr(pack, lock)
        return
    verify(pack.read_bytes(), lock["PackageSha256"], pack.name)
    print("Verified", pack)
    prepare_fonts(options.inputs)


if __name__ == "__main__":
    main()
