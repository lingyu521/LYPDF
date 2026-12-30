# SPDX-License-Identifier: GPL-3.0-only
"""Read the working tree, without building or contacting a service."""
import argparse
import ast
from graphlib import TopologicalSorter
import hashlib
import json
from pathlib import Path
import re
import subprocess
from urllib.parse import unquote
import xml.etree.ElementTree as ET

from handbook import validate as validate_handbook

ROOT = Path(__file__).resolve().parents[1]


def check(condition, message):
    if not condition:
        raise ValueError(message)


def text(path):
    return path.read_text(encoding="utf-8-sig")


def data(path):
    return json.loads(text(path))


def inputs():
    # A source companion may have no Git metadata. Do not inspect local builds,
    # caches, sandbox state or other worktrees.
    if (ROOT / ".git").exists():
        names = subprocess.check_output(
            ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"], cwd=ROOT
        ).decode().split("\0")
        return [ROOT / name for name in names if name and (ROOT / name).is_file()]
    roots = ["src", "build", "docs", "examples", "installer", "licenses", "native", "Resources", "scripts"]
    excluded = {"bin", "obj", "dist", "__pycache__"}
    return [f for f in ROOT.iterdir() if f.is_file()] + [
        f for name in roots for f in (ROOT / name).rglob("*")
        if f.is_file() and excluded.isdisjoint(f.relative_to(ROOT).parts)
    ]


def projects(files):
    solution = ET.parse(ROOT / "LYPDF.slnx")
    members = {ROOT / entry.attrib["Path"] for entry in solution.iter("Project")}
    actual = {p for p in files if p.suffix == ".csproj" and p.is_relative_to(ROOT / "src")}
    check(actual == members and actual, f"Solution membership differs: {actual ^ members}")
    graph = {}
    hosts = []
    for path in sorted(members):
        check(path.with_name("packages.lock.json").is_file(), f"Missing lock for {path.name}")
        root = ET.parse(path)
        refs = {(path.parent / entry.attrib["Include"].replace("\\", "/")).resolve()
                for entry in root.iter("ProjectReference")}
        check(refs <= members, f"Unknown project reference in {path.name}")
        graph[path.stem] = {ref.stem for ref in refs}
        if root.findtext(".//SelfContained") == "true":
            check(root.findtext(".//RuntimeIdentifier") == "win-x64" and
                  "$(LYPdfRuntimePatch)" in text(path), f"Host runtime mismatch: {path.name}")
            hosts.append(path.stem)
    list(TopologicalSorter(graph).static_order())
    for leaf in ["PdfViewer.Core", "PdfViewer.Automation", "PdfViewer.Localization", "LYPDF.Cursors", "PdfViewer.Search"]:
        check(not graph[leaf], f"Unexpected dependency from {leaf}")
    check(graph["LYPDF.Mcp"] == {"PdfViewer.Automation"}, "MCP must use the neutral contract")
    check(graph["PdfViewer.Services"] <= {"PdfViewer.Core", "PdfViewer.Automation"}, "Services layer drift")
    check(set(hosts) == {"LYPDF.WinUI", "LYPDF.Mcp", "LYPDF.Automation.Worker", "LYPDF.Cad.Worker"},
          f"Unexpected self-contained hosts: {hosts}")
    for project, refs in graph.items():
        check(set(hosts).isdisjoint(refs), f"{project} references an executable host")
    return {k: sorted(v) for k, v in graph.items()}


def documentation():
    index = ROOT / "docs/adr/README.md"
    decisions = sorted(index.parent.glob("[0-9][0-9][0-9][0-9]-*.md"))
    check(len({p.name[:4] for p in decisions}) == len(decisions) > 0, "Duplicate or missing ADR number")
    catalog = text(index)
    for p in decisions:
        check(f"]({p.name})" in catalog, f"ADR missing from index: {p.name}")
    docs = [ROOT / "AGENTS.md", ROOT / "README.md", ROOT / "README.en.md",
            ROOT / "docs/architecture.md", index, *decisions, *(ROOT / "docs/development").glob("*.md")]
    links = 0
    for doc in docs:
        for target in re.findall(r"\]\(([^)#\s]+)", text(doc)):
            if ":" in target:
                continue
            path = (doc.parent / unquote(target)).resolve()
            check(path.is_relative_to(ROOT) and path.exists(), f"Missing local target in {doc.name}: {target}")
            links += 1
    return len(decisions), links


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, help="New evidence file")
    args = parser.parse_args()
    files = inputs()
    stats = {}
    sizes = {}
    for path in files:
        suffix = path.suffix.lower()
        stats[suffix or "(none)"] = stats.get(suffix or "(none)", 0) + 1
        if suffix in {".slnx", ".csproj", ".props", ".targets", ".xml", ".svg", ".xaml", ".manifest"}:
            tree = ET.parse(path)
            if suffix == ".xaml":
                for element in tree.iter():
                    attrs = element.attrib
                    mode = attrs.get("SpinButtonPlacementMode")
                    if attrs.get("Property", "").split(".")[-1] == "SpinButtonPlacementMode":
                        mode = attrs.get("Value")
                    check(mode != "Compact", f"Floating NumberBox buttons obscure nearby controls in {path.name}")
        elif suffix == ".json":
            data(path)
        elif suffix == ".py":
            ast.parse(text(path), filename=str(path))
        elif suffix == ".cs" and path.is_relative_to(ROOT / "src"):
            source = text(path)
            sizes[path.relative_to(ROOT).as_posix()] = len(source.splitlines())
            check(not re.search(r"\bNumberBoxSpinButtonPlacementMode\s*\.\s*Compact\b", source),
                  f"Floating NumberBox buttons obscure nearby controls in {path.name}")

    graph = projects(files)
    decisions, links = documentation()
    handbook = validate_handbook(ROOT, files)
    print(f"Handbook {handbook['revision']}: {handbook['modules']} modules, "
          f"{handbook['requirements']} requirements, {handbook['links']} local references.")
    mcp = data(ROOT / "docs/mcp/version.json")
    tools = re.findall(r'yield return Tool\("([^"]+)"', text(ROOT / "src/PdfViewer.Mcp/PdfViewer/Mcp/ToolCatalog.cs"))
    check(sorted(tools) == sorted(mcp["publicTools"]) and len(set(tools)) == len(tools) > 0,
          "MCP names differ from the documented tool list")
    check(mcp["productVersion"] == data(ROOT / "licenses/release-license.json")["version"],
          "MCP and desktop product versions differ")
    catalog = data(ROOT / "src/PdfViewer.Localization/PdfViewer.Localization.Resources.catalog.json")
    check(len({item["key"] for item in catalog}) == len(catalog) > 0, "Duplicate or missing UI keys")
    for item in catalog:
        key = "S_" + hashlib.sha256(item["zhCN"].encode()).hexdigest()[:12]
        check(item["key"] == key and item["enUS"].strip(), f"Invalid translation entry: {key}")

    graphics = data(ROOT / "build/reviewed-graphics.json")
    photos = {p.relative_to(ROOT).as_posix() for p in files if p.suffix.lower() in {".png", ".ico", ".jpg", ".jpeg"}}
    check(photos == set(graphics), "Source images and reviewed file list differ")
    for name, digest in graphics.items():
        check(hashlib.sha256((ROOT / name).read_bytes()).hexdigest() == digest, f"Changed image: {name}")
    result = dict(checkedFiles=len(files), extensions=stats, projectReferences=graph, handbook=handbook,
                  csharpFiles=len(sizes), csharpLines=sum(sizes.values()),
                  largestSources=sorted(sizes.items(), key=lambda pair: -pair[1])[:10],
                  decisions=decisions, localLinks=links, tools=len(tools),
                  translations=len(catalog), images=len(photos))
    if args.output:
        with args.output.open("x", encoding="utf-8") as output:
            json.dump(result, output, ensure_ascii=False, indent=2)
    print(f"Checked {len(graph)} projects, {len(sizes)} C# files, {decisions} ADRs, {links} local links, "
          f"{len(tools)} MCP tools, {len(catalog)} translations, {len(photos)} images.")


if __name__ == "__main__":
    main()
