# SPDX-License-Identifier: GPL-3.0-only
"""Validate the source links, optional frozen icons and optional Git source ZIP offline."""
import argparse
import hashlib
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

INVENTORY = "docs/development/icon-evidence.json"
ORTHO = "Resources/IconLibrary/2026-10-28-status-aids/DrawingOrtho.svg"
NOTICE = {
    "lucide": ("Lucide.txt", "ISC / MIT (Feather)"),
    "ionicons": ("Ionicons-LICENSE.txt", "MIT"),
    "iconoir": ("Iconoir-LICENSE.txt", "MIT"),
    "ant-design": ("Ant-Design-Icons-LICENSE.txt", "MIT"),
    "material-symbols": ("Material-Design-Icons.txt", "Apache-2.0"),
    "fluent-system": ("FluentUI-System-Icons.txt", "MIT"),
}


def require(test, message):
    if not test:
        raise ValueError(message)


def sha256(content):
    return hashlib.sha256(content).hexdigest().upper()


def svg_files(base):
    return {p.relative_to(base).as_posix(): sha256(p.read_bytes())
            for p in (base / "Resources/Icons").rglob("*") if p.suffix.lower() == ".svg"}


def check_archive(root, archive, runtime, sources, notices):
    with ZipFile(archive) as package:
        files = [name for name in package.namelist() if not name.endswith("/")]
        require(len(set(name.casefold() for name in files)) == len(files), "Duplicate ZIP entries")
        allowed = sources.keys() | runtime.keys() | {ORTHO}
        actual = {name.removeprefix("LYPDF/") for name in files
                  if name.casefold().startswith(("lypdf/resources/icons/", "lypdf/resources/iconlibrary/"))
                  and name.casefold().endswith((".svg", ".tsx"))}
        require(actual == allowed, f"Unexpected or missing artwork in source ZIP: {actual ^ allowed}")
        for name in allowed | notices.keys() | {INVENTORY, "docs/development/icon-provenance.md"}:
            require(package.read("LYPDF/" + name) == (root / name).read_bytes(),
                    f"Source ZIP does not match the reviewed file: {name}")


def verify(root, candidate=None, archive=None):
    data = json.loads((root / INVENTORY).read_text(encoding="utf-8-sig"))
    require(data["schema"] == 2, "Unexpected icon inventory format")
    all_sources, notices = data["upstream"], data["notices"]
    sources = {}
    for key, source in all_sources.items():
        name = source["file"]
        require(name.startswith("Resources/IconLibrary/") and name.endswith(".svg")
                and ".." not in name and "\\" not in name and name not in sources, name)
        require(re.fullmatch(r"https://raw\.githubusercontent\.com/[^/]+/[^/]+/[a-f0-9]{40}/.+\.svg",
                             source["url"]), f"Unpinned source: {name}")
        raw = (root / name).read_bytes()
        require(sha256(raw) == source["sha256"], f"Changed upstream source: {name}")
        # SHA-1 here identifies the Git object. File integrity uses SHA-256 above.
        blob = hashlib.sha1(b"blob " + str(len(raw)).encode() + b"\0" + raw, usedforsecurity=False)
        require(blob.hexdigest() == source["gitBlob"], f"Unexpected upstream Git object: {name}")
        sources[name] = source["sha256"]
    runtime, used, referenced_notices = {}, set(), set()
    for item in data["assets"]:
        name = item["asset"]
        require(re.fullmatch(r"Resources/Icons/[A-Za-z0-9]+\.svg", name)
                and name not in runtime, f"Duplicate or invalid runtime key: {name}")
        require(item["requiresEvidence"] is False and item["adaptation"] and item["review"],
                f"Incomplete evidence: {name}")
        require((root / item["reference"]).is_file(), f"Missing reference: {name}")
        src = item["sources"]
        if src:
            for key in src:
                require(key in all_sources, f"Unresolved source for {name}: {key}")
                notice, license_name = NOTICE[key.split("/")[0]]
                require(item["notice"] == "licenses/texts/" + notice and item["license"] == license_name,
                        f"Incorrect attribution: {name}")
            require(item["reference"] == all_sources[src[0]]["file"], f"Incorrect source link: {name}")
            used.update(src)
        else:
            require(item["notice"] == "LICENSE" and item["license"] == "GPL-3.0-only"
                    and item["review"] in {"项目原作记录", "本轮新绘制"}, f"Unclassified artwork: {name}")
        referenced_notices.add(item["notice"])
        runtime[name] = item["sha256"]
    require(runtime and svg_files(root) == runtime, "Runtime SVG set or hash differs from inventory")
    require(used == all_sources.keys() and referenced_notices == notices.keys(), "Orphaned sources or notices")
    require(sha256((root / ORTHO).read_bytes()) == runtime["Resources/Icons/DrawingOrtho.svg"],
            "DrawingOrtho does not match its recorded design")
    for name in runtime:
        svg = ET.parse(root / name).getroot()
        require(svg.tag == "{http://www.w3.org/2000/svg}svg" and svg.get("viewBox") and len(svg),
                f"Invalid runtime SVG: {name}")
    if candidate:
        require(svg_files(candidate) == runtime, "Frozen SVG set or hash differs from inventory")
    for name, digest in notices.items():
        for base in ([root, candidate] if candidate else [root]):
            require(sha256((base / name).read_bytes()) == digest, f"Changed notice in {base}: {name}")
    if archive:
        check_archive(root, archive, runtime, sources, notices)
    return len(runtime), len(sources), len(notices)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidate", type=Path)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    try:
        counts = verify(Path(__file__).resolve().parents[1], args.candidate, args.archive)
    except (ValueError, KeyError, OSError, ET.ParseError) as error:
        parser.error(str(error))
    print("ICON_FILES_VERIFIED runtime=%d upstream=%d notices=%d" % counts)
