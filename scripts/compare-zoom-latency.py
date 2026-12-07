import argparse
import json
from pathlib import Path
from statistics import median, quantiles

parser = argparse.ArgumentParser(description="Compare two LYPDF foreground zoom runs")
parser.add_argument("before", type=Path)
parser.add_argument("after", type=Path)
parser.add_argument("--output", type=Path)
args = parser.parse_args()

def read(directory, filename):
    return json.loads((directory / filename).read_text(encoding="utf-8-sig"))

logs = [read(d, "zoom-latency.json") for d in (args.before, args.after)]
configs = [read(d, "config.json") for d in (args.before, args.after)]
assert all(v["Passed"] for v in logs)
assert configs[0]["nativeEngine"] == configs[1]["nativeEngine"]
assert configs[0]["fixtures"] == configs[1]["fixtures"]

metrics = ("firstFrameMs", "fullFrameMs", "firstReadyMs", "fullReadyMs", "dispatchMs",
           "gateMs", "nativeMs", "regionCalls", "pageRequests", "staleBatches", "fullFromFirstInputMs")

def stats(rows):
    return {field: {"median": round(median(observe[field] for observe in rows), 3),
                    "p90": round(quantiles([observe[field] for observe in rows], n=10, method="inclusive")[-1], 3),
                    "max": round(max(observe[field] for observe in rows), 3)}
            for field in metrics}

def geometry(rows):
    return {tuple(round(r[key], 3) for key in ("viewportWidth", "viewportHeight", "scale", "x", "y", "width", "height"))
            for r in rows}

summary = {"builds": configs, "groups": []}
key = lambda r: (r["drawing"], r["scenario"])
for drawing, scenario in sorted({key(r) for r in logs[0]["entries"]}):
    old, new = [[r for r in run["entries"] if key(r) == (drawing, scenario)] for run in logs]
    assert len(old) == len(new) == (7 if scenario == "notch" else 3)
    assert all(r["firstFrameMs"] <= r["fullFrameMs"] for r in old + new)
    old_geom = geometry(old)
    new_geom = geometry(new)
    old_pixels = {r["pixelSha256"] for r in old}
    new_pixels = {r["pixelSha256"] for r in new}
    record = {"drawing": drawing, "scenario": scenario, "repetitions": len(old),
              "before": stats(old), "after": stats(new),
              "geometriesMatch": old_geom == new_geom, "baselinePixelVariants": len(old_pixels),
              "candidatePixelVariants": len(new_pixels), "candidateTrialsMatchingBaselinePixels":
                  sum(r["pixelSha256"] in old_pixels for r in new)}
    summary["groups"].append(record)
    print(drawing[:6], scenario, "; ".join(f"{m}: {record['before'][m]['median']:.1f} -> {record['after'][m]['median']:.1f}"
          for m in ("firstFrameMs", "fullFrameMs", "dispatchMs", "gateMs", "nativeMs", "regionCalls", "staleBatches")),
          f"; geometry={record['geometriesMatch']}; pixels={record['candidateTrialsMatchingBaselinePixels']}/{len(new)}")
def accepted(group):
    before = group["before"]["fullFrameMs"]["median"]
    after = group["after"]["fullFrameMs"]["median"]
    same_notch_geometry = group["scenario"] != "notch" or group["geometriesMatch"]
    before_p90 = group["before"]["fullFrameMs"]["p90"]
    after_p90 = group["after"]["fullFrameMs"]["p90"]
    tail_ok = after_p90 <= max(before_p90 + 20, before_p90 * 1.15)
    return same_notch_geometry and tail_ok and after <= before * 1.03 and (
        group["candidateTrialsMatchingBaselinePixels"] == group["repetitions"])

summary["passed"] = all(accepted(group) for group in summary["groups"])
print("Release checks:", summary["passed"])
if args.output:
    args.output.write_text(json.dumps(summary, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
