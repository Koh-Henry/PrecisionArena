"""Summarize completed Step 3 batches. Only the reserved foreground run can score gameplay gates."""
import argparse
from collections import Counter, defaultdict
import json
import math
from pathlib import Path

from cost import RANKED, compare_frames, require, schedule, summary, validate_reports


def pooled(histograms):
    # Reproduce DevTools.BaselineReport.Merged using raw bucket counts, independently of its Markdown.
    buckets = Counter()
    maximum = 0
    for item in histograms:
        require(sum(n for _, n in item["buckets"]) == item["count"] > 0, "Incorrect histogram count")
        maximum = max(maximum, item["max"])
        for upper, n in item["buckets"]:
            require(n > 0 and upper > 0, "Invalid bucket")
            buckets[upper] += n
    count = buckets.total()
    require(count > 0, "No frames")
    results = dict(n=count, max=maximum)
    seen = 0
    for upper, n in sorted(buckets.items()):
        seen += n
        for p in (50, 95, 99):
            if seen >= math.ceil(count * p / 100):
                results.setdefault("p" + str(p), min(maximum, upper))
    return results


def work(rows):
    samples = defaultdict(lambda: defaultdict(list))
    for row in rows:
        if row["warmup"]:
            continue
        group = samples[row["variant"]]
        for stage, series in row["workUs"].items():
            # Preserve cold lifecycle calls separately from measured round hooks.
            if stage in ("begin", "end") and len(series) > 1:
                group["warmup-" + stage].append(series[0])
                series = series[1:]
            group[stage].extend(series)
        group["touched"].extend(row["touchedUs"])
    return {v: {k: summary(xs) for k, xs in group.items()} for v, group in samples.items()}


def gameplay(output, rows, mode):
    groups = defaultdict(list)
    seen = set()
    foreground = mode == "foreground"
    if foreground:
        run = json.loads((output / "run.json").read_text())
        require(run["mode"] == mode and run["power"], "Missing foreground environment")
    for row in rows:
        test, v = row["test"], row["variant"]
        case = f"{row['index']:02d}-{test}-{v}"
        paths = sorted((output / case / "profile/Godot/app_userdata/Precision Arena/diagnostics").glob("*.json"))
        reports = [json.loads(p.read_bytes()) for p in paths]
        validate_reports(reports, test, foreground)
        for i, (r, p) in enumerate(zip(reports, paths)):
            if not i and test != "single":
                continue
            dest = output / "measured" / f"{test}-{v}" / p.name
            require(dest.read_bytes() == p.read_bytes(), "Selected report differs from original")
            seen.add(dest)
            groups[test, r["rulesetId"], v].append(r)
    require(seen == set((output / "measured").glob("*/*.json")), "Extra measured rounds")
    if mode in ("ranked", "foreground"):
        for test in RANKED:
            audit = json.loads((output / f"{test}-audit.json").read_text())
            require(audit["admitted"] == audit["released"] == 3 and audit["checked"] == 9 and not audit["failed"],
                    "Incomplete audit")
            if foreground:
                expected = sorted([run["builds"][v]["id"], test, "completed", "files_match" if v == "N" else "none", 3, 3]
                                  for v in "OAN")
                require(audit["rounds"] == expected, "Mismatched audit")
    stats = {}
    for (test, rule, variant), reports in sorted(groups.items()):
        key = test + "/" + rule
        stats.setdefault(key, {})[variant] = {
            "rounds": len(reports),
            "framesUs": pooled(r["frames"]["intervalUs"] for r in reports),
            "processUs": pooled(r["frames"]["processUs"] for r in reports),
            "pumpUs": pooled(r["pumps"]["durationUs"] for r in reports),
            "decisionUs": pooled(r["shots"]["callbackToDecisionUs"] for r in reports),
            "awaitingPostDraw": sum(r["shots"]["awaitingPostDraw"] for r in reports)
        }
    for group in stats.values():
        p99 = {v: group[v]["framesUs"]["p99"] for v in "OAN"}
        if foreground:
            group["absolute"] = {v: t <= 6940 for v, t in p99.items()}
            group["relative"] = {
                b + "/" + a: dict(changePercent=round(100*(p99[b]/p99[a]-1), 3),
                                   passed=compare_frames(p99[a], p99[b])[1]) for a, b in ("OA", "AN", "ON")
            }
    return stats


def report(output, mode):
    rows = json.loads((output / "results.json").read_text())
    expected = [(i+1, v, test, not n and i < 3) for i, (v, test, n) in enumerate(schedule(mode))]
    require(expected == [(r["index"], r["variant"], r["test"], r["warmup"]) for r in rows], "Batch incomplete or out of order")
    measured = [r for r in rows if not r["warmup"]]
    metrics = ["wallMs"] if mode == "control" else ["menuMs", "checkUs", "peak", "steady", "wallMs"]
    if mode == "foreground":
        metrics.append("sessionPeak")
    costs = {v: {k: summary(r[k] for r in measured if r["variant"] == v)
                 for k in metrics if k != "checkUs" or v == "N"} for v in "OAN"}
    result = dict(mode=mode, launches=costs)
    if mode != "control":
        result["workUs"] = work(rows)
        result["within500us"] = {v: {k: stat["p99"] <= 500 for k, stat in stages.items()}
                                 for v, stages in result["workUs"].items()}
    if mode not in ("startup", "control"):
        result["groups"] = gameplay(output, rows, mode)
    (output / "summary.json").write_text(json.dumps(result, indent=2))
    print(mode, "validated", len(rows), "launches,", len(result.get("groups", {})), "gameplay groups")
    if mode == "foreground":
        for name, group in result["groups"].items():
            print(name, "6.94 ms", group["absolute"], "5% comparisons", group["relative"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=("startup", "control", "single", "ranked", "foreground"))
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    report(args.output, args.mode)
