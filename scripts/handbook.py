# SPDX-License-Identifier: GPL-3.0-only
"""Validate the engineering handbook. Build the local view only on explicit request."""
from argparse import ArgumentParser
from datetime import date
import hashlib
import json
from pathlib import Path
import re
from urllib.parse import unquote


ROOT = Path(__file__).resolve().parents[1]
KEY = r"[A-Z]{2,8}-[0-9]{2}"
LINK = re.compile(r"\[([^]\n]+)\]\(([^)\n]+)\)")
REV = re.compile(r"^修订 (R\d{3,}) · ([0-9]+\.[0-9]+\.[0-9]+(?:-[\w.]+)?) · (\d{4}-\d{2}-\d{2})$", re.M)
STATES = {"本机实测": "实机", "自动通过": "自动化", "已暂停": "历史实测", "待复核": "历史实测",
          "待联验": "待测", "待用户验收": "待测", "待发行": "材料核对", "待验证": "待测"}
# These records must be usable without private files, Git or an installed app.
PRIVATE = re.compile(r"(?i)(?:\b[A-Z]:[\\/]|file:/{2}|\\\\[^\\\s]+\\|"
                     r"(?:^|[\s(])(?:/home/|/Users/)|(?:\b(?:api_key|access_token|password)\s*[:=]\s*\S+))")
ICON = "Resources/IconLibrary/schemes/violet/app-preview.png"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read(path):
    return path.read_text(encoding="utf-8-sig")


def stamp(body, origin):
    matches = REV.findall(body)
    require(len(matches) == 1, f"{origin}: expected one revision, version and date")
    date.fromisoformat(matches[0][2])
    return matches[0]


def table(body, header, origin):
    """One simple pipe table per requested heading. Fail closed on ambiguous rows."""
    lines = body.splitlines()

    def cells(line):
        require(line.startswith("|") and line.endswith("|"), f"{origin}: malformed table row {line[:60]}")
        return [part.strip() for part in line[1:-1].split("|")]

    indexes = [i for i, line in enumerate(lines) if line.startswith("|") and cells(line) == header.split()]
    require(len(indexes) == 1, f"{origin}: missing or duplicate table {header}")
    start = indexes[0] + 1
    require(start < len(lines) and len(cells(lines[start])) == len(header.split()) and
            all(re.fullmatch(r":?-{3,}:?", c) for c in cells(lines[start])), f"{origin}: invalid table separator")
    result = {}
    for line in lines[start + 1:]:
        if not line.strip():
            break
        row = cells(line)
        key = row[0]
        require(len(row) == len(header.split()) and all(row), f"{origin}: empty or extra cell at {key}")
        require((not header.startswith("编号") or re.fullmatch(KEY, key)) and key not in result, f"{origin}: invalid or duplicate ID {key}")
        result[key] = row[1:]
    require(result, f"{origin}: empty table {header}")
    if header.startswith("编号"):
        # An extra table split by an empty line must not silently lose requirements.
        candidates = re.findall(r"^\|\s*(" + KEY + r")\s*\|", body, re.M)
        require(list(result) == candidates, f"{origin}: rows outside expected table")
    return result


def same_ids(expected, actual, origin):
    delta = set(expected) ^ set(actual)
    require(not delta, f"{origin}: ID mismatch {sorted(delta)}")


def target(root, document, value, known):
    name = unquote(value)
    require(not re.search(r"[:\\?#\s]", name) and not name.startswith("/"),
            f"{document.name}: expected portable local reference {value}")
    path = (document.parent / name).resolve()
    require(path.is_relative_to(root) and path.exists(), f"{document.name}: missing or external target {value}")
    relative = path.relative_to(root).as_posix()
    require(relative.split("/")[0].lower() not in {"local", "artifacts", "archive", ".git"} and
            (path.is_dir() or known is None or relative in known),
            f"{document.name}: private or untracked input {relative}")
    return path


def resolve_entry(root, origin, link, known):
    match = LINK.fullmatch(link)
    require(match is not None, f"{origin.name}: expected one link, got {link}")
    return match[1], target(root, origin, match[2], known)


def check_spec(root, spec, key, fields, known):
    source, test, decision, case = fields
    symbol, code = resolve_entry(root, spec, source, known)
    test_name, script = resolve_entry(root, spec, test, known)
    label, adr = resolve_entry(root, spec, decision, known)
    src = code.relative_to(root).as_posix()
    probe = script.relative_to(root).as_posix()
    require((src.startswith("src/") and not src.startswith("src/PdfViewer.Tests/") and code.suffix == ".cs") or
            (code.parent == root / "scripts" and code.suffix in {".py", ".ps1"} and not code.stem.startswith("test")),
            f"{key}: invalid production source {src}")
    require(re.fullmatch(r"[A-Za-z_]\w*", symbol) and re.search(rf"\b{symbol}\b", read(code)),
            f"{key}: implementation symbol {symbol} missing from {src}")
    require((re.fullmatch(r"src/PdfViewer\.Tests/\w+Tests\.cs", probe) or
             re.fullmatch(r"scripts/test[-_][\w-]+\.(ps1|py)", probe)) and
            test_name in {script.name, script.stem} and read(script).strip(), f"{key}: invalid test entry {probe}")
    if script.suffix == ".cs":
        require(re.search(r"\[(?:Fact|Theory)\b", read(script)), f"{key}: no test in {probe}")
    require(adr.parent == root / "docs/adr" and adr.suffix == ".md" and
            re.fullmatch(r"ADR-\d{4}", label) and adr.name.startswith(label[4:] + "-") and
            f"]({adr.name})" in read(adr.parent / "README.md"), f"{key}: invalid or unindexed ADR {label}")
    return dict(symbol=symbol, source=src, test=probe, test_name=test_name, adr=label,
                decision=adr.name, case=case)


def collect(root, known=None):
    docs = root / "docs"
    fixed = {name: docs / (name + ".md") for name in ("MASTER", "STATUS", "CHANGELOG")}
    master, status, changes = (read(p) for p in fixed.values())
    identity = stamp(master, "MASTER")
    revision, version, day = identity
    require(stamp(status, "STATUS") == stamp(changes, "CHANGELOG") == identity, "Handbook revision mismatch")
    versions = re.findall(r'AssemblyInformationalVersion\("([^"]+)"\)', read(root / "build/LYPDF.AssemblyVersion.cs"))
    require(versions == [version] == [json.loads(read(root / "licenses/release-license.json"))["version"]],
            f"Handbook product version mismatch: {version}")
    revisions = re.findall(r"^## (R\d{3,})\s", changes, re.M)
    require(revisions and revisions[0] == revision and len(revisions) == len(set(revisions)),
            "CHANGELOG: latest revision missing or duplicate")
    spec_files = set((docs / "specifications").glob("*.md"))
    proofs = set((docs / "evidence").glob("*.md")) - {docs / "evidence/README.md"}
    standards = docs / "standards/README.md"
    index = docs / "evidence/README.md"
    examples = root / "examples/README.md"
    controlled = [*fixed.values(), *spec_files, *proofs, standards, index, examples]
    links = 0
    for path in controlled:
        body = read(path)
        require(not PRIVATE.search(body), f"{path.name}: private path or credential in engineering records")
        require("](" not in LINK.sub("", body), f"{path.name}: malformed link")
        for _, href in LINK.findall(body):
            target(root, path, href, known)
            links += 1
    examples_map = table(read(examples), "编号 入口 观察点", "examples")
    evidence = {}
    for path in sorted(proofs):
        rev = path.stem
        require(rev in revisions and f"[{rev}]({path.name})" in read(index), f"Unindexed evidence {rev}")
        stamped = stamp(read(path), path.name)
        require(stamped[0] == rev and (rev != revision or stamped == identity), f"Evidence revision mismatch {rev}")
        evidence[rev] = table(read(path), "编号 证据类型 观察与边界 依据", path.name)
    require(set(evidence) == set(revisions), "Evidence and revision index differ")
    states = table(status, "编号 能力 进度 依据 后续工作", "STATUS")
    modules, intro, seen, used = [], [], set(), set()
    for section in re.split(r"^## ", master, flags=re.M)[1:]:
        name, _, raw = section.partition("\n")
        if not re.search(r"^\|\s*编号", raw, re.M):
            intro.append((name, raw.strip()))
            continue
        refs = [x for x in LINK.findall(raw) if x[1].startswith("specifications/")]
        require(len(refs) == 1, f"{name}: one module specification required")
        path = target(root, fixed["MASTER"], refs[0][1], known)
        require(path in spec_files and path not in used and read(path).startswith(f"# {name}验收细则\n"),
                f"{name}: mismatched module specification")
        used.add(path)
        rows = table(raw, "编号 能力 用户操作 通过条件", name)
        specs = table(read(path), "编号 实现入口 验证入口 决策 复现与判定", path.name)
        same_ids(rows, specs, name)
        entries = []
        for key, (title, task, accept) in rows.items():
            require(key not in seen and key in states, f"{key}: duplicate or missing status")
            seen.add(key)
            cap, state, ref, todo = states[key]
            require(cap == title and state in STATES, f"{key}: status name or state differs")
            rev, evidence_file = resolve_entry(root, fixed["STATUS"], ref, known)
            require(rev in evidence and evidence_file == docs / "evidence" / (rev + ".md") and key in evidence[rev],
                    f"{key}: missing matching evidence {rev}")
            level, finding, link = evidence[rev][key]
            require(STATES[state] == level, f"{key}: evidence level {level} incompatible with {state}")
            label, basis = resolve_entry(root, evidence_file, link, known)
            spec = check_spec(root, path, key, specs[key], known)
            require((basis.parent == docs / "adr" and basis.name == spec["decision"] and label == spec["adr"]) or
                    (basis.parent == docs / "development" and basis.suffix == ".md"),
                    f"{key}: evidence source differs from specification")
            entries.append(dict(id=key, title=title, task=task, accept=accept, state=state, todo=todo,
                                level=level, finding=finding, ref=rev, basis=basis.relative_to(docs).as_posix(),
                                **spec))
        modules.append(dict(title=name, intro=raw.strip().split("\n")[0], spec=path.name, entries=entries))
    require(modules and used == spec_files, "Missing or orphaned module specification")
    same_ids(seen, states, "STATUS")
    require(set(evidence[revision]) <= seen, "Current evidence contains unknown ID")
    probes = {i["id"]: i["test"] for m in modules for i in m["entries"]}
    for key, (link, _) in examples_map.items():
        _, probe = resolve_entry(root, examples, link, known)
        require(probes.get(key) == probe.relative_to(root).as_posix(), f"{key}: example differs from test entry")
    require(len(intro) >= 3 and re.search(r"^## 风险跟踪$", status, re.M), "Missing scope or risk section")
    stages = table(status.split("## 需求状态")[0], "阶段 已有工作 验收边界", "STATUS phases")
    return dict(version=version, revision=revision, day=day, modules=modules, intro=intro, links=links,
                summary=status.split("## 当前工作\n")[-1].split("\n## ")[0].strip(),
                risks=status.split("## 风险跟踪\n")[-1].strip(), phases=stages,
                standards=read(standards), lead=master.split("\n\n")[2], changes=changes,
                digest=hashlib.sha256(b"".join(p.read_bytes() for p in sorted(controlled))).hexdigest())


def validate(root=ROOT, files=None, *, write=False, require_html=False):
    root = root.resolve()
    known = None if files is None else {p.relative_to(root).as_posix() for p in files}
    model = collect(root, known)
    icon = (root / ICON).read_bytes()
    require(hashlib.sha256(icon).hexdigest().lower() ==
            json.loads(read(root / "build/reviewed-graphics.json"))[ICON].lower(), "Unreviewed handbook artwork")
    from handbook_view import render
    page = render(model, icon).encode("utf-8")
    html = root / "docs/MASTER.html"
    require(not html.is_symlink() and html.resolve().parent == root / "docs", "Unexpected HTML destination")
    if write:
        import tempfile
        with tempfile.NamedTemporaryFile(dir=html.parent, delete=False, suffix=".tmp") as stream:
            stream.write(page)
        Path(stream.name).replace(html)
    if require_html or html.exists():
        require(html.is_file() and html.read_bytes() == page,
                "Missing or stale docs/MASTER.html. Run python -B scripts/handbook.py --write-html")
    return dict(revision=model["revision"], version=model["version"], modules=len(model["modules"]),
                requirements=sum(len(m["entries"]) for m in model["modules"]), links=model["links"],
                documentsSha256=model["digest"], htmlSha256=hashlib.sha256(page).hexdigest(),
                localHtmlVerified=html.is_file())


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--write-html", action="store_true")
    modes.add_argument("--require-html", action="store_true")
    options = parser.parse_args()
    print(json.dumps(validate(write=options.write_html, require_html=options.require_html), indent=2))
