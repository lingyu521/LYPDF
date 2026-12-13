# SPDX-License-Identifier: GPL-3.0-only
"""Check the beta.2 Inno migration policy and model directory states without installing."""
import argparse
import json
import re
from pathlib import Path, PureWindowsPath


def check(ok, description):
    if not ok:
        raise ValueError(description)


def catalog(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))["sha256"]
    return {name.replace("\\", "/"): digest.lower() for name, digest in data.items()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--previous", type=Path, help="Published beta.2 payload-sha256.json")
    parser.add_argument("--current", type=Path, help="New payload-sha256.json")
    args = parser.parse_args()
    script = (Path(__file__).resolve().parents[1] / "installer/LYPDF.iss").read_text(encoding="utf-8-sig")
    prepare = script.split("function PrepareToInstall(", 1)[1]
    remember = script.split("procedure RememberBeta2Directory();", 1)[1].split("procedure RetireBeta2File(", 1)[0]
    final = script.split("procedure CurStepChanged(", 1)[1].split("function IsRetiredBundledOcrPack(", 1)[0]
    must = ["if CurStep <> ssDone then Exit;", "if VerifiedBeta2Directory = '' then Exit;",
            "if not SameDirectory(VerifiedBeta2Directory, ExpandConstant('{app}')) then Exit;"]
    check(all(s in final and final.index(s) < final.index("RetireBeta2File(") for s in must), "Missing success guard")
    check(prepare.index("VerifiedBeta2Directory := '';") < prepare.index("DirectoryProblem()")
          < prepare.index("check-lypdf-startup.ps1") < prepare.index("RememberBeta2Directory();"),
          "Upgrade identity must be captured during successful preflight")
    for condition in ("if not IsUpgradeInPlace() then Exit;", "if PreviousVersion <> '1.0.0-beta.2' then Exit;",
                      "if (GetPathAttributes(Entry) and $400) <> 0 then Exit;",
                      "if not IsRetiredBundledFile('artifact.json'", "if not IsRetiredBundledFile('LYPDF.WinUI.exe'"):
        check(condition in remember, f"Missing identity guard: {condition}")
    check("if not IsRetiredBundledFile(RelativePath, ExpectedHash, '') then Exit;" in script,
          "Missing file-level identity guard")
    entries = re.findall(r"RetireBeta2File\('([^']+)', '([0-9a-f]{64})'\);", final)
    paths = {name.replace("\\", "/"): digest for name, digest in entries}
    check(len(entries) == len(paths) == len({name.casefold() for name in paths}) == 25, "Unexpected retired set")
    for name in paths:
        path = PureWindowsPath(name)
        check(not path.anchor and ".." not in path.parts and not set(name).intersection("*?:")
              and ((name.startswith("docs/") and path.suffix in {".md", ".png"})
                   or name in {"Resources/Icons/RegionOutlineArrow.original.svg",
                               "Resources/Icons/RegionSolidArrow.original.svg"}), name)
    if args.previous:
        old = catalog(args.previous)
        for key in ("artifact.json", "LYPDF.WinUI.exe"):
            check(f"IsRetiredBundledFile('{key}', '{old[key]}', '')" in remember, f"Identity hash for {key}")
        check(all(old.get(k) == v for k, v in paths.items()), "Retired file is not a beta.2 original")
    if args.current:
        current = catalog(args.current)
        check(not ({k.casefold() for k in paths} & {k.casefold() for k in current}), "Would remove current asset")
        if args.previous:
            check(old.keys() - current.keys() == paths.keys(), "Mismatch between release delta and retirement list")

    # This is an in-memory model, separate from the real Inno installer.
    cases = 0
    for key, digest in paths.items():
        for previous, success, redirected, actual, expected in (
                (True, True, False, digest, True), (False, True, False, digest, False),
                (True, False, False, digest, False), (True, True, True, digest, False),
                (True, True, False, "modified", False), (True, True, False, None, False)):
            retire = previous and success and not redirected and paths.get(key) == actual
            check(retire == expected, f"Migration state mismatch for {key}")
            cases += 1
    print(json.dumps({"staticChecks": "passed", "retirementPaths": len(paths), "modelCases": cases,
                      "checkedPreviousCatalog": bool(args.previous), "checkedCurrentCatalog": bool(args.current),
                      "installed": False}))


if __name__ == "__main__":
    main()
