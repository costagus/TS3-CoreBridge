"""Compare two Companion64 CAS exports. Python 3.9+, standard library only."""
import argparse
import csv
import json
import math
from pathlib import Path

PROBES = {
    25: "GetVisibleCASParts", 26: "SetTypeCategory", 27: "LoadParts",
    28: "PopulateGrid", 29: "Clothing.HideUnusedIcons", 30: "Hair.HideUnusedIcons",
}
GRID_PROBES = {
    31: "Clear",
    32: "BeginPopulating",
    33: "AddGridItem",
    34: "LoadLayout",
    35: "CreateGridItems",
    36: "AddItem",
    37: "LoadXMLString",
    38: "PartDataGetPreset",
    39: "AddPresetGridItem",
    40: "GetCASThumbnailImage",
    41: "ObjectMatchesFilter",
    42: "GetCustomContentType",
    43: "GetDesignPreset",
    44: "SetCASPart",
    45: "PartDataNumPresets",
    46: "PartDataGetPresetId",
    47: "GetUIImageFromThumbnailKey",
    48: "ActiveWardrobeContains",
    49: "GetWornPart",
    50: "DesignPresetCompare",
    51: "GetWindowByExportID",
    52: "UpdateScrollbar",
    53: "Refresh",
    54: "ItemRowsChanged",
}
FIELDS = ("callCount", "totalMs", "avgMs", "maxMs")
FRAMES = ("sampleCount", "avgMs", "minMs", "p50Ms", "p95Ms", "p99Ms", "onePercentLowMs",
          "maxMs", "rollingP95Ms", "rollingOnePercentLowMs")
MEMORY = ("sampleCount", "currentTotalVaMb", "currentCommittedMb", "peakCommittedMb",
          "currentMonoUsedMb", "currentFreeMb", "currentLargestFreeMb", "minLargestFreeMb",
          "currentMonoBytesPerSec", "avgMonoBytesPerSec", "totalPositiveMonoAllocBytes")


def number(value):
    if value is None or value == "":
        return None
    if isinstance(value, bool):
        raise ValueError("Expected a number, got a boolean")
    x = float(value)
    if not math.isfinite(x) or x < 0:
        raise ValueError(f"Invalid metric {value}")
    return x


def read_export(path):
    summary = {}
    if path.suffix.lower() == ".json":
        summary = json.loads(path.read_text(encoding="utf-8-sig"))
        if not isinstance(summary, dict) or not isinstance(summary.get("topHotspots"), list):
            raise ValueError(f"{path}: expected Companion64 summary JSON")
        rows = summary["topHotspots"]
    elif path.suffix.lower() == ".csv":
        with path.open(encoding="utf-8-sig", newline="") as stream:
            reader = csv.DictReader(stream)
            if not {"probeId", *FIELDS}.issubset(reader.fieldnames or []):
                raise ValueError(f"{path}: expected hotspots CSV, not frames")
            rows = list(reader)
    else:
        raise ValueError(f"{path}: expected .csv or .json")
    probes = {}
    for row in rows:
        key = int(row["probeId"])
        if key not in PROBES and key not in GRID_PROBES:
            continue
        if key in probes:
            raise ValueError(f"{path}: duplicate probe {key}")
        values = {field: number(row[field]) for field in FIELDS}
        if values["callCount"] is None or not values["callCount"].is_integer():
            raise ValueError(f"{path}: invalid count for probe {key}")
        probes[key] = values
    return probes, summary


def load(path, warnings):
    probes, summary = read_export(path)
    # JSON contains only top N. Prefer the complete CSV when both files agree.
    for suffix, sibling in (("_summary.json", "_hotspots.csv"), ("_hotspots.csv", "_summary.json")):
        if not path.name.endswith(suffix):
            continue
        other = path.with_name(path.name[:-len(suffix)] + sibling)
        if not other.is_file():
            break
        more, info = read_export(other)
        full, top = (more, probes) if summary else (probes, more)
        if any(key not in full or full[key] != row for key, row in top.items()):
            raise ValueError(f"Conflicting exports: {path} and {other}")
        probes, summary = full, summary or info
    if not summary:
        warnings.append(f"{path.name}: no summary, global metrics unavailable.")
    return probes, summary


def compare(a, b, threshold):
    warnings = []
    (left, sa), (right, sb) = load(a, warnings), load(b, warnings)
    lines = ["# CAS comparison", "", f"A = `{a.name}` / B = `{b.name}`",
             "", "Delta = B - A. Percentages use A as baseline. Missing values are N/A.", "",
             "| Probe / metric | A | B | Delta | Delta % |", "|---|---:|---:|---:|---:|"]

    def row(label, x, y, direction=0):
        def fmt(v):
            return "N/A" if v is None else f"{v:.4f}".rstrip("0").rstrip(".")
        change = percent = "N/A"
        if x is not None and y is not None:
            diff = y - x
            change = fmt(diff)
            if x:
                percent = f"{100 * diff / x:+.2f}%"
            if direction * diff > 0:
                warnings.append(f"Regression: {label} ({fmt(x)} -> {fmt(y)}).")
        lines.append(f"| {label} | {fmt(x)} | {fmt(y)} | {change} | {percent} |")

    expected = dict(PROBES)
    if (left.keys() | right.keys()) & GRID_PROBES.keys():
        expected.update(GRID_PROBES)
    for key, name in expected.items():
        first, second = left.get(key, {}), right.get(key, {})
        x, y = first.get("callCount"), second.get("callCount")
        for side, count in (("A", x), ("B", y)):
            if count is None:
                warnings.append(f"{side}: probe {key} missing. Check export top N, timing and model proxies.")
            elif not count:
                warnings.append(f"{side}: probe {key} has zero calls. Check EA path and model proxies.")
        if x is not None and y is not None and x != y and (not x or abs(y-x) / x > threshold):
            warnings.append(f"Unequal sample: probe {key} ({int(x)} vs {int(y)} calls).")
        for field in FIELDS:
            row(f"{key} {name} / {field}", first.get(field), second.get(field),
                int(field != "callCount" and bool(x and y)))

    if GRID_PROBES.keys() & (left.keys() | right.keys()):
        lines += ["", "## Synchronous cost per PopulateGrid call", "",
                  "Inclusive totals divided by probe 28 calls. Nested rows overlap.", "",
                  "| Probe / ms per grid | A | B | Delta | Delta % |", "|---|---:|---:|---:|---:|"]
        def per_grid(run, probe):
            count = run.get(28, {}).get("callCount")
            total = run.get(probe, {}).get("totalMs")
            return total / count if count and total is not None else None
        for key, name in GRID_PROBES.items():
            row(f"{key} {name}", per_grid(left, key), per_grid(right, key))

    lines += ["", "## Global metrics", "",
              "| Metric | A | B | Delta | Delta % |", "|---|---:|---:|---:|---:|"]
    for section, fields in (("frameStats", FRAMES), ("memoryStats", MEMORY)):
        first, second = sa.get(section) or {}, sb.get(section) or {}
        for field in fields:
            if field not in first and field not in second:
                continue
            direction = 0 if field in ("sampleCount", "currentTotalVaMb") else -1 if "Free" in field else 1
            if first.get("sampleCount") == 0 or second.get("sampleCount") == 0:
                direction = 0
            row(f"{section} / {field}", number(first.get(field)), number(second.get(field)), direction)
    lines += ["", "## Warnings", ""] + [f"- {message}" for message in warnings or ["None."]]
    return "\n".join(lines) + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("a", type=Path)
    parser.add_argument("b", type=Path)
    parser.add_argument("--markdown", type=Path)
    parser.add_argument("--count-threshold", type=float, default=20, help="Allowed call-count drift in percent")
    args = parser.parse_args()
    if not math.isfinite(args.count_threshold) or args.count_threshold < 0:
        parser.error("Threshold must be a non-negative number")
    try:
        report = compare(args.a, args.b, args.count_threshold / 100)
        if args.markdown:
            if args.markdown.suffix.lower() != ".md":
                parser.error("Use a .md output file")
            args.markdown.write_text(report, encoding="utf-8")
        print(report, end="")
    except (OSError, ValueError, TypeError, KeyError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
