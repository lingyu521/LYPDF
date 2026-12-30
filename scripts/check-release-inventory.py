# SPDX-License-Identifier: GPL-3.0-only
"""Check the files of a built desktop candidate against the recorded inputs."""
import argparse
import hashlib
import json
import subprocess
import sys
from pathlib import Path


def data(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    candidate = args.candidate.absolute()
    if not candidate.is_dir():
        parser.error("Candidate directory is missing or inaccessible.")
    release = data(candidate / "artifact.json")
    if data(root / "licenses/release-license.json")["version"] != release["version"]:
        parser.error("Candidate version differs from the source.")
    host_modules = {Path(host).with_suffix(".dll").name: Path(host).with_suffix(".dll")
                    for host in release["hostSha256"] if host.endswith(".exe")}
    search = data(root / "build-inputs.lock.json")["search"]["payload"]
    if ("PdfViewer.Search.dll" not in release["managedSha256"] or
            release.get("searchSha256") != search or
            set(search) != {"LYPDF.Search.Native.dll", "licenses/Unicode-LICENSE.txt"}):
        parser.error("Desktop search dependencies differ from the source lock.")
    for section in ["searchSha256", "hostSha256", "managedSha256", "assetSha256", "uiResourceSha256"]:
        for path, expected in release[section].items():
            relative = host_modules.get(path, path) if section == "managedSha256" else path
            if digest(candidate / relative) != expected.upper():
                parser.error(f"Frozen file has changed: {path}")
    subprocess.run([sys.executable, str(root / "scripts/check_icon_sources.py"),
                    "--candidate", str(candidate)], check=True, stdout=subprocess.DEVNULL)
    inventory = data(root / "docs/development/icon-evidence.json")["assets"]
    icons = {item["asset"]: item["sha256"] for item in inventory}
    installed = {path.relative_to(candidate).as_posix(): digest(path)
                 for path in (candidate / "Resources/Icons").rglob("*.svg")}
    if icons != installed or len(inventory) != len(icons):
        parser.error("SVG files or checksums differ from the evidence inventory.")
    notices = (candidate / "licenses/THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8-sig")
    if notices != (root / "docs/legal/THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8-sig"):
        parser.error("The packaged and source notices differ.")
    versions = {}
    for path in release["hostSha256"]:
        if path.endswith(".runtimeconfig.json"):
            frameworks = data(candidate / path)["runtimeOptions"]["includedFrameworks"]
            versions[path] = next(row["version"] for row in frameworks if row["name"] == "Microsoft.NETCore.App")
    if len(versions) != 4 or len(set(versions.values())) != 1 or f".NET {next(iter(versions.values()))}" not in notices:
        parser.error("Check .NET versions on all four hosts against the notices.")
    for path in ["Microsoft.WindowsAppRuntime.Bootstrap.dll", "Microsoft.WindowsAppRuntime.Bootstrap.Net.dll",
                 "licenses/PRIVACY-NOTICE.md", "licenses/SOURCE-AVAILABILITY.md", "LICENSE", "COPYRIGHT", "NOTICE"]:
        if not (candidate / path).is_file():
            parser.error(f"Missing reader file: {path}")
    texts = {digest(path) for path in (candidate / "licenses/texts").rglob("*") if path.is_file()}
    manifest = data(root / "licenses/license-manifest.json")["files"]
    missing = [entry["component"] for entry in manifest if entry["sha256"].upper() not in texts]
    if missing:
        parser.error("Unmatched notice text: " + ", ".join(missing))
    args.output.write_text(json.dumps(dict(
        version=release["version"], build=release["buildId"], dotnet=versions,
        svgFiles=len(icons), licenseFilesMatched=len(manifest),
        unresolvedIcons=[item["asset"] for item in inventory if item["requiresEvidence"]],
        scope="File inventory only. Source coverage, licensing and signing require separate review."
    ), ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
