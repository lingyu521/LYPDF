# SPDX-License-Identifier: GPL-3.0-only
"""Audit a source ZIP against a release or stage verified inputs in a new directory."""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import re
from xml.etree import ElementTree
from zipfile import ZipFile

from distribution_scope import MODEL_ENTRIES, check_inference, check_sources


def require(valid, message):
    if not valid:
        raise ValueError(message)


def digest(raw):
    return hashlib.sha256(raw).hexdigest().upper()


def verify(raw, expected, name):
    require(digest(raw) == expected.upper(), f"SHA-256 mismatch: {name}")
    return raw


def load(path):
    return json.loads(path.read_bytes())


def exact_members(archive, names):
    members = archive.namelist()
    require(set(members) == set(names) and len(members) == len(set(members)),
            "Missing, extra or duplicated ZIP entries")


def inspect_model(archive, source):
    lock, = json.loads(source("licenses/ocr-model-lock.json"))
    name = lock["Id"] + ".lyocr"
    require(re.fullmatch(r"[\w-]+\.lyocr", name), "Invalid model name")
    raw = verify(archive.read("third-party/OcrPacks/" + name), lock["PackageSha256"], name)
    trusted, = [row for row in json.loads(source("Resources/Ocr/trusted-models.json"))
                if not row.get("LegacyManifest")]
    require(all(lock[k] == trusted[k] for k in ("Id", "Version", "ManifestSha256")),
            "Current model trust entry does not match the release")
    with ZipFile(io.BytesIO(raw)) as pack:
        m = json.loads(verify(pack.read("manifest.json"), lock["ManifestSha256"], "manifest.json"))
        require(all(lock[k] == m[k] for k in ("Id", "Version")), "Model identity mismatch")
        required = MODEL_ENTRIES - {"manifest.json"}
        exact_members(pack, required | {"manifest.json"})
        require(len(m["Files"]) == len(required) and {f["Name"] for f in m["Files"]} == required,
                "Incomplete model inventory")
        for item in m["Files"]:
            key = item["Name"]
            payload = verify(pack.read(key), item["Sha256"], key)
            require(len(payload) == item["Size"], f"Wrong model item length: {key}")
            if key.endswith(("LICENSE.txt", "NOTICE.txt")):
                require(payload == source("licenses/texts/ocr/" + key), f"Unmatched attribution: {key}")
        history = json.loads(pack.read("training-provenance.json"))
        require(set(history["replaced"]) == {"rec.onnx", "dict.txt"}, "Review modified model files")
        upstream = history["inherited_sources"]
        require({item["Repository"] for item in upstream} ==
                {"PaddlePaddle/PP-OCRv6_small_det_onnx", "PaddlePaddle/PP-OCRv6_small_rec_onnx"}
                and all(row["License"] == "Apache-2.0" and
                        re.fullmatch("[a-f0-9]{40}", row["Revision"]) for row in upstream),
                "Review the upstream model references and license labels")
    return name, raw, history


def package_locks(archive):
    locks = {}
    for name in archive.namelist():
        if name.endswith("/packages.lock.json"):
            for target in json.loads(archive.read(name))["dependencies"].values():
                for package, entry in target.items():
                    if entry["type"] == "Project":
                        continue
                    key = (package.lower(), entry["resolved"])
                    require(locks.setdefault(key, entry["contentHash"]) == entry["contentHash"],
                            f"Conflicting restore locks: {key}")
    require(locks, "Missing NuGet locks")
    return locks


def inspect_cache(directory, key, origin, locked):
    package, version = key
    require(all(re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9.+_-]*", n) for n in key),
            f"Malformed NuGet identity: {key}")
    folder = directory / package / version
    pack = folder / f"{package}.{version}.nupkg"
    with pack.open("rb") as stream:
        sha256 = hashlib.file_digest(stream, "sha256").hexdigest()
    require(sha256 == origin["sha256"].lower(), f"NuGet archive differs from provenance: {key}")
    with pack.open("rb") as stream:
        sha512 = base64.b64encode(hashlib.file_digest(stream, "sha512").digest()).decode()
    require(sha512 == pack.with_suffix(".nupkg.sha512").read_text(encoding="utf-8-sig").strip(),
            f"NuGet .sha512 differs from the archive: {key}")
    # NuGet's restore contentHash and the signed archive's SHA-512 have separate scopes.
    if locked:
        require(load(folder / ".nupkg.metadata")["contentHash"] == locked,
                f"Restored NuGet contentHash differs from lock: {key}")
    with ZipFile(pack) as pkg:
        spec, = [name for name in pkg.namelist() if name.lower().endswith(".nuspec")]
        metadata = ElementTree.fromstring(pkg.read(spec)).find("{*}metadata")
        require((metadata.findtext("{*}id").lower(), metadata.findtext("{*}version")) == key,
                f"NuGet ID or version mismatch: {key}")
        repo = metadata.find("{*}repository")
        require((repo.attrib if repo is not None else {}) == (origin.get("repository") or {}),
                f"NuGet source reference mismatch: {key}")
        license_info = metadata.find("{*}license")
        expected = {} if license_info is None else dict(license_info.attrib, text=license_info.text)
        require(expected == dict(origin["license"]), f"NuGet license metadata differs: {key}")
        return metadata.findtext("{*}licenseUrl") if not expected else None


def inspect_search(source, version, candidate):
    """Only admit the reader's own search binaries after checking the paired source and receipt."""
    raw = source("build-inputs.lock.json")
    lock = json.loads(raw)
    native = "LYPDF.Search.Native.dll"
    managed = "PdfViewer.Search.dll"
    notice = "licenses/Unicode-LICENSE.txt"
    # Only pre-search releases may omit the source lock.
    if "search" not in lock and re.fullmatch(r"1\.0\.0-beta\.(?:[1-9]|1[01])", version):
        if candidate:
            receipt = load(candidate / "artifact.json")
            require("searchSha256" not in receipt and not any(
                p.name.lower() in (native.lower(), managed.lower()) for p in candidate.rglob("*.dll")),
                "Search module without source lock")
        return None, None

    require(isinstance(lock.get("search"), dict), "Missing search input lock")
    search = lock["search"]
    inputs = {"native/build.ps1", "native/pdf_index.c", "native/pdf_index.def",
              "native/pdf_index.h", "native/search.inc", "data/initials.bin",
              "data/make_initials.py", "data/Unicode-LICENSE.txt"}
    require(set(search) == {"abi", "inputs", "payload"} and type(search["abi"]) is int
            and search["abi"] == 7 and set(search["inputs"]) == inputs
            and set(search["payload"]) == {native, notice}, "Invalid search inventory or ABI")
    payload = search["payload"]
    require(payload[notice] == search["inputs"]["data/Unicode-LICENSE.txt"]
            and all(re.fullmatch("[0-9A-F]{64}", value) for value in payload.values()),
            "Invalid search payload or Unicode attribution")
    prefix = "src/PdfViewer.Search/"
    for name in inputs:
        verify(source(prefix + name), search["inputs"][name], prefix + name)
    require(b"uint32_t pdf_abi(void) { return 7; }" in source(prefix + "native/pdf_index.c")
            and b"pdf_abi() != 7" in source(prefix + "Index.cs")
            and source(prefix + "PdfViewer.Search.csproj"), "Search ABI source mismatch")
    report = dict(abi=7, inputsChecked=len(inputs), payload=payload, deployed=False)
    if not candidate:
        return report, None

    receipt = load(candidate / "artifact.json")
    require(receipt["version"] == version and receipt["buildInputLockSha256"] == digest(raw)
            and receipt.get("searchSha256") == payload, "Search build receipt mismatch")
    hosts = receipt["managedSha256"]
    require(set(hosts) == {"LYPDF.WinUI.dll", "LYPDF.Mcp.dll", "LYPDF.Automation.Worker.dll",
                           "LYPDF.Cad.Worker.dll", "LYPDF.Cursors.dll", "PdfViewer.Automation.dll",
                           "PdfViewer.Localization.dll", "PdfViewer.Core.dll", "PdfViewer.Services.dll",
                           managed} and receipt["desktopNativeSha256"] == lock["native"]["sha256"],
            "Unexpected host or engine inventory")
    expected = {**payload, managed: hosts[managed]}
    names = {Path(key).name.lower() for key in expected}
    require({p.relative_to(candidate).as_posix() for p in candidate.rglob("*")
             if p.name.lower() in names} == set(expected), "Missing or misplaced search payload")
    for name, sha in expected.items():
        verify((candidate / name).read_bytes(), sha, name)
    report.update(deployed=True, managedSha256=hosts[managed])
    return report, hosts | receipt["desktopNativeSha256"] | {native: payload[native]}


def match_dlls(candidate, cache, deployed, local):
    """Tie actual third-party DLLs to pinned NuGet bytes, including projection files."""
    if local is None:
        release = load(candidate / "artifact.json")
        local = release["managedSha256"] | release["desktopNativeSha256"]
    files = {}
    for path in candidate.rglob("*.dll"):
        sha = digest(path.read_bytes())
        if path.name in local:
            require(local[path.name].upper() == sha, f"Unexpected host or native module: {path.name}")
            continue
        key = (path.name.lower(), path.stat().st_size, sha)
        files.setdefault(key, []).append(path.relative_to(candidate).as_posix())
    sizes = {(name, length) for name, length, _ in files}
    found = {}
    for record in sorted(deployed):
        name, version = record.split("/")
        with ZipFile(cache / record / f"{name}.{version}.nupkg") as pkg:
            for info in pkg.infolist():
                key = (info.filename.rsplit("/", 1)[-1].lower(), info.file_size)
                if key not in sizes:
                    continue
                item = (*key, digest(pkg.read(info)))
                if item in files:
                    found.setdefault(item, set()).add(record)
    require(files and files.keys() == found.keys(),
            f"Unattributed DLLs: {sorted(k[0] for k in files.keys() - found.keys())}")
    return [dict(sha256=item[2], paths=sorted(files[item]), packages=sorted(found[item]))
            for item in sorted(files)]


def check_package_notices(archive, cache, packages, model):
    notices = json.loads(archive.read("LYPDF/licenses/license-manifest.json"))
    count = 0
    for row in notices["files"]:
        references = [(package, row["version"], row["upstream_file"])
                      for package in row.get("package_ids", [])]
        if "nuget_file" in row:
            references.append(row["nuget_file"].split("/", 2))
        for name, version, member in references:
            require((name, version) in packages, f"Unknown notice source: {name} {version}")
            with ZipFile(cache / name / version / f"{name}.{version}.nupkg") as pkg:
                verify(pkg.read(member), row["sha256"], row["file"])
            count += 1
    deps = json.loads(archive.read("LYPDF/licenses/ocr-dependency-manifest.json"))
    for entry in deps["Packages"]:
        key = entry["Id"].lower(), entry["Version"]
        require(packages[key]["sha256"].lower() == entry["PackageSha256"].lower(),
                f"Unexpected OCR package: {key}")
    (rapid, version), = [key for key in packages if key[0] == "rapidocrnet"]
    with ZipFile(cache / rapid / version / f"{rapid}.{version}.nupkg") as pkg, ZipFile(io.BytesIO(model)) as pack:
        require(pkg.read("models/v5/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx") == pack.read("cls.onnx"),
                "Model classifier differs from the verified RapidOcrNet package")
    return count


def inspect_packages(archive, cache, candidate, model, local):
    locks = package_locks(archive)
    origins = json.loads(archive.read("third-party/nuget-source-origins.json"))
    packages = {(o["id"].lower(), o["version"]): o for o in origins}
    require(len(packages) == len(origins) and locks.keys() <= packages.keys(),
            "Duplicate or missing NuGet source records")
    license_links = {}
    if cache:
        for key, origin in packages.items():
            url = inspect_cache(cache, key, origin, locks.get(key))
            if url:
                license_links["/".join(key)] = url
    count = check_package_notices(archive, cache, packages, model) if cache else 0
    deployed = set()
    if candidate:
        hosts = list(candidate.rglob("*.deps.json"))
        require(len(hosts) == 4, "Expected four host dependency manifests")
        for host in hosts:
            for name, metadata in load(host)["libraries"].items():
                if metadata["type"] not in ("package", "runtimepack"):
                    continue
                key = tuple(name.lower().removeprefix("runtimepack.").split("/"))
                require(key in packages, f"Missing NuGet record for runtime dependency {name}")
                if metadata["type"] == "package":
                    require(metadata["sha512"] == "sha512-" + locks[key], f"Host restore mismatch: {name}")
                deployed.add("/".join(key))
    mapped = match_dlls(candidate, cache, deployed, local) if cache and candidate else []
    return dict(verifiedDllCopies=sum(len(item['paths']) for item in mapped), dllOrigins=mapped,
                originCount=len(packages), cacheChecked=len(packages) if cache else 0,
                originalNoticeMatches=count, classifierMatched=bool(cache),
                lockedCount=len(locks), licenseLinks=license_links,
                sourceCommitNotListed=sorted("/".join(k) for k, o in packages.items()
                                             if not (o.get("repository") or {}).get("commit")),
                hostPackageReferences=sorted(deployed))


def inspect_notices(source, candidate):
    manifest = json.loads(source("licenses/license-manifest.json"))
    names = set()
    for row in manifest["files"]:
        name = row["file"]
        require(name not in names, f"Duplicate notice record: {name}")
        names.add(name)
        path = "licenses/texts/" + name
        raw = verify(source(path), row["sha256"], path)
        if candidate:
            require((candidate / path).read_bytes() == raw, f"Deployed notice mismatch: {name}")
    if candidate:
        folder = candidate / "licenses/texts"
        require(names == {p.relative_to(folder).as_posix() for p in folder.rglob("*") if p.is_file()},
                "Unexpected files in the deployed notice directory")
    for name in ("PROJECT-LICENSING.md", "SOURCE-AVAILABILITY.md", "THIRD-PARTY-NOTICES.md"):
        raw = source("licenses/" + name)
        require(raw == source("docs/legal/" + name), f"Inconsistent notice copies: {name}")
        if candidate:
            require(raw == (candidate / "licenses" / name).read_bytes(), f"Stale deployed notice: {name}")
    return len(names)


def inspect_native(archive, source, manifest, directory, candidate):
    native = json.loads(source("build-inputs.lock.json"))["native"]
    commit = native["sourceCommit"]
    require(commit == manifest["nativeBaseRevision"], "Native commit mismatch")
    upstream = json.loads(source("licenses/license-manifest.json"))["pdfium_commit"]
    with ZipFile(io.BytesIO(archive.read(f"native/LYpdfium-{commit[:12]}.zip"))) as engine:
        require(engine.comment.decode().strip() == commit and engine.testzip() is None,
                "Invalid LYpdfium source archive")
        require(json.loads(engine.read("LYpdfium/lypdfium-manifest.json"))["upstreamBase"] == upstream,
                "Inconsistent PDFium upstream base")
        require(engine.read("LYpdfium/LICENSE") == source("licenses/texts/PDFium.txt"),
                "PDFium license mismatch")
        for name in ["DEPS", "BUILD.gn", "patches/skia-hairline-raster.patch"]:
            require(engine.getinfo("LYpdfium/" + name).file_size > 0, f"Missing native input: {name}")
        for name, hashes in native.get("archiveLineEndings", {}).items():
            raw = engine.read("LYpdfium/" + name)
            require(hashlib.sha256(raw).hexdigest().upper() in (hashes["crlf"], hashes["lf"]),
                    f"Unknown native input: {name}")
            verify(raw.replace(b"\r\n", b"\n"), hashes["lf"], name)
    require(archive.getinfo("native/args.gn").file_size > 0, "Missing GN configuration")
    patches = (native["annotationPatchSha256"] | native["renderPatchSha256"]
               | native.get("maintenancePatchSha256", {}))
    require(patches == manifest["nativePatchHashes"], "Source manifest patch set mismatch")
    for name, expected in patches.items():
        verify(source("native/patches/" + name), expected, name)
    files = {}
    folders = [directory]
    if candidate:
        folders.extend([candidate / "Automation/worker", candidate / "Automation/cad-worker"])
    for name, expected in native["sha256"].items():
        require(re.fullmatch(r"[a-zA-Z0-9_+.-]+\.dll", name), f"Invalid DLL name: {name}")
        for folder in folders:
            files[name] = verify((folder / name).read_bytes(), expected, str(folder / name))
    require("LYpdfium.dll" in files, "No native engine in the lock")
    return files, dict(engine=commit, upstream=upstream, patches=len(patches),
                       binaries=len(files), copiesChecked=len(files) * len(folders))


def inspect(args):
    candidate = args.candidate
    with ZipFile(args.source_archive) as archive:
        manifest = json.loads(archive.read("SOURCE-REVISION.json"))
        require(manifest["schemaVersion"] == 1 and re.fullmatch("[a-f0-9]{40}", manifest["revision"]),
                "Missing or malformed source revision")
        managed = {"LYPDF/" + p: h for p, h in manifest["managedFiles"].items()}
        require(set(manifest["sourceInputs"]) == {
            "native/LYpdfium-" + manifest["nativeBaseRevision"][:12] + ".zip", "native/args.gn",
            "third-party/OcrPacks/ppocrv6-shx-small.lyocr", "third-party/nuget-source-origins.json"
        }, "Review source input list. A matching OCR pack is required.")
        entries = managed | manifest["sourceInputs"]
        exact_members(archive, entries.keys() | {"SOURCE-REVISION.json"})
        for name, expected in entries.items():
            require("\\" not in name and not any(part in ("", ".", "..") or ":" in part
                    for part in name.split("/")), f"Invalid archive member: {name}")
            verify(archive.read(name), expected, name)

        def source(path):
            return archive.read("LYPDF/" + path)

        with args.source_archive.open("rb") as stream:
            sha = hashlib.file_digest(stream, "sha256").hexdigest().upper()
        release = json.loads(source("licenses/release-license.json"))
        require(manifest["license"] == release["spdx"] == "GPL-3.0-only" and
                manifest["version"] == release["version"], "Mismatched release identity")
        verify(source("LICENSE"), release["licenseSha256"], "GPLv3")
        if candidate:
            receipt = load(candidate / "licenses/SOURCE-BUILD.json")
            require(receipt["sha256"].upper() == sha and receipt["file"] == args.source_archive.name and
                    all(receipt[k] == manifest[k] for k in ("revision", "nativeBaseRevision", "license")),
                    "Source archive not paired with this candidate")
            for name in ["LICENSE", "licenses/release-license.json", "licenses/license-manifest.json",
                         "licenses/ocr-model-lock.json", "Resources/Ocr/trusted-models.json",
                         "Resources/Fonts/font-package.json"]:
                require((candidate / name).read_bytes() == source(name), f"Stale deployed file: {name}")
        native, engine = inspect_native(archive, source, manifest, args.native_from or candidate, candidate)
        count = inspect_notices(source, candidate)
        require(count == sum(name.startswith("LYPDF/licenses/texts/") for name in managed),
                "Unlisted source notice")
        model_name, model, history = inspect_model(archive, source)
        scope_review = check_inference(model)
        scope_review["approvedSourceGraphics"] = check_sources(archive)
        model_notice = source("licenses/OCR-MODEL-NOTICE.md")
        for field in (b"Apache-2.0", b"rec.onnx", b"dict.txt", b"ppocrv6-shx-small",
                      *(row["Revision"].encode() for row in history["inherited_sources"])):
            require(field in model_notice, "Incomplete model modification notice")
        if candidate:
            require((candidate / "licenses/OCR-MODEL-NOTICE.md").read_bytes() == model_notice,
                    "Missing or stale OCR modification notice")
        font = json.loads(source("Resources/Fonts/font-package.json"))
        require(font["File"] == "SarasaFixedSC.ttc", "Review font family and redistribution notes")
        ttc = verify(source("Resources/Fonts/" + font["File"]), font["Sha256"], font["File"])
        require(ttc.startswith(b"ttcf") and int.from_bytes(ttc[8:12], "big") == len(font["Faces"]) == 2,
                "Unexpected font collection")
        if candidate:
            require(list(candidate.rglob("*.lyocr")) == [candidate / "OcrPacks" / model_name] and
                    (candidate / "OcrPacks" / model_name).read_bytes() == model, "Deployed OCR mismatch")
            require((candidate / "Resources/Fonts" / font["File"]).read_bytes() == ttc,
                    "Deployed font mismatch")
        search, local = inspect_search(source, manifest["version"], candidate)
        packages = inspect_packages(archive, args.packages_directory, candidate, model, local)
    if args.prepare_directory:
        # Never overlay an existing directory or extract arbitrary archive paths.
        output = args.prepare_directory
        output.mkdir()
        inputs = {"native": native, "fonts": {font["File"]: ttc}, "OcrPacks": {model_name: model}}
        for folder, files in inputs.items():
            (output / folder).mkdir()
            for name, raw in files.items():
                with (output / folder / name).open("xb") as stream:
                    stream.write(raw)
    return dict(version=manifest["version"], revision=manifest["revision"], sourceSha256=sha,
                checkedAgainstRelease=candidate is not None, managedFiles=len(managed),
                sourceInputs=manifest["sourceInputs"], notices=count, native=engine, search=search, nuget=packages,
                modelHistory=history, inferenceScope=scope_review, font=font["File"], prepared=args.prepare_directory is not None,
                scope="Local file identities only. No rights, publisher or full rebuild certification.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-archive", type=Path, required=True)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--candidate", type=Path, help="Release directory containing licenses/SOURCE-BUILD.json")
    group.add_argument("--native-from", type=Path, help="Directory of the eight matching native DLLs")
    parser.add_argument("--packages-directory", type=Path, help="Optional restored global-packages directory")
    parser.add_argument("--prepare-directory", type=Path, help="New directory to create after successful checks")
    parser.add_argument("--output", type=Path, required=True, help="New JSON report file")
    args = parser.parse_args()
    if args.output.exists() or not args.output.parent.is_dir():
        parser.error("Choose a new report file in an existing directory.")
    report = inspect(args)
    with args.output.open("x", encoding="utf-8") as output:
        json.dump(report, output, indent=2, ensure_ascii=False)
        output.write("\n")
    print(f"Verified {report['revision'][:12]}. Report: {args.output}")


if __name__ == "__main__":
    main()
