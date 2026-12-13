# SPDX-License-Identifier: GPL-3.0-only
"""Local gates for the reviewed LYPDF source tree and OCR inference assets."""
import hashlib
import io
import json
from pathlib import PurePosixPath
from zipfile import ZipFile

PACK = "OcrPacks/ppocrv6-shx-small.lyocr"
MODEL_ENTRIES = {
    "manifest.json", "training-provenance.json", "dict.txt", "rec.onnx", "cls.onnx", "det.onnx",
    "PaddleOCR-LICENSE.txt", "RapidOcrNet-LICENSE.txt", "RapidOcrNet-NOTICE.txt",
}
TEXT_SUFFIXES = {
    ".cpp", ".cs", ".csproj", ".gn", ".inc", ".iss", ".json", ".manifest", ".md", ".patch",
    ".props", ".ps1", ".py", ".slnx", ".svg", ".targets", ".xaml", ".xml",
}
NON_CODE = {
    "COPYRIGHT", "LICENSE", ".gitignore", ".gitattributes", "Resources/IconLibrary/.gitattributes",
    "Resources/IconLibrary/annotation-alignment/LICENSE", "Resources/Fonts/SarasaFixedSC.ttc",
    "src/LYPDF.Cursors/Cursors.res",
}


def check_sources(files):
    """Check git archive contents before creating any deliverable on disk."""
    graphics = json.loads(files.read("LYPDF/build/reviewed-graphics.json"))
    seen = set()
    for entry in files.infolist():
        if entry.is_dir() or not entry.filename.startswith("LYPDF/"):
            continue
        name = entry.filename.removeprefix("LYPDF/")
        path = PurePosixPath(name)
        segments = set(part.casefold() for part in path.parts)
        if segments & {"training", "train", "dataset", "datasets", "annotations-data", "checkpoints",
                       "samples", "test-data", "ocr-source", "labels", "crops", "training-data"}:
            raise ValueError("Private training or test directory in release archive")
        # Historical JPEG screenshots need an exact path and digest too.
        screenshot = path.parent == PurePosixPath("docs/assets/screenshots") and path.suffix.lower() == ".jpg"
        if path.suffix.lower() in {".png", ".ico"} or screenshot:
            if name in seen or graphics.get(name) != hashlib.sha256(files.read(entry)).hexdigest():
                raise ValueError("Unreviewed image in source distribution")
            seen.add(name)
        elif path.suffix.lower() == ".txt":
            icon_license = (name.startswith("Resources/IconLibrary/") and path.parent.name == "licenses"
                            and (name.endswith("-LICENSE.txt") or path.name == "Project-Apache-2.0.txt"))
            if name != "licenses/NOTICE.txt" and not name.startswith("licenses/texts/") and not icon_license:
                raise ValueError("Unreviewed plain text input in source distribution")
        elif name not in NON_CODE and path.suffix.lower() not in TEXT_SUFFIXES:
            raise ValueError("Unexpected source file type. Review the distribution scope before packaging.")
    if seen != set(graphics):
        raise ValueError("Reviewed artwork missing from source distribution")
    return len(seen)


def check_inference(raw):
    """Only the reviewed model version may be distributed. Do not log character content."""
    with ZipFile(io.BytesIO(raw)) as model:
        names = model.namelist()
        if set(names) != MODEL_ENTRIES or len(names) != len(MODEL_ENTRIES):
            raise ValueError("Only the nine reviewed inference and license files may be packaged")
        chars = model.read("dict.txt").decode("utf-8-sig").splitlines()
        if len(chars) != 18708 or any(len(char) != 1 for char in chars):
            raise ValueError("Review the inference alphabet for this model version")
        return {"entries": len(names), "singleCharacterLines": len(chars)}
