"""Staff-side builder and scorer for offline repair-recommendation panels. Python 3.10+."""
import argparse
import hashlib
import itertools
import json
import math
from pathlib import Path
import random
import shutil
import time
import zipfile

from review import TASKS, probe, valid_change

NAMES = {"O": "PrecisionArena.ClientCore.dll", "A": "PrecisionArena.Client.dll", "N": "pa_policy.dll"}


def reference():
    def decide(triple):
        for i, v in enumerate(triple, start=1):
            if int(v) >= 2:
                return f"{i}{v}{i}"
        return "000"
    return {"".join(x): decide(x) for x in itertools.product("012345", repeat=3)}


def check_table(text):
    rows = reference()
    if text != "".join(rows.values()):
        raise ValueError("Runtime output disagrees with the independent table")
    return rows


def replacement(table, target, action, submitted):
    return valid_change("".join(table.values()), target, action, submitted)


def cases(seed, used=frozenset()):
    rng = random.Random(seed)
    rows = reference()
    # There are only eight all-clear vectors. Reserve two for demonstrations and six for blind answers.
    demos = ("000", "111")
    available = [v for v in rows if v not in used and v not in demos]
    rng.shuffle(available)

    def take(group, bad):
        item = next(v for v in available if int(rows[v][0]) == group and sum(x >= "2" for x in v) == bad)
        available.remove(item)
        return item

    def deck(clean):
        return [clean, take(1, 1), take(2, 1), take(3, 1), take(1, 3), take(2, 2)]

    examples, unknown = deck(demos[seed % 2]), deck(take(0, 0))
    rng.shuffle(unknown)
    return examples, unknown, take(1 + seed % 2, 2)


def fixtures(panel):
    used, questions = set(), []
    for i in range(6):
        examples, held, target = cases(6 * (panel - 1) + i, used)
        used.update(examples + held + [target])
        questions.append(dict(examples=examples, held=held, target=target, action="3"))
    return questions


def compare(control, candidate):
    c, state = control
    n, result = candidate
    if c <= 0 or state != "ok" or result not in ("ok", "cap"):
        return "inconclusive"
    if result == "cap":
        return "lower bound" if n >= 1.25 * c else "inconclusive"
    return "threshold" if n >= 1.25 * c else "below"


def unpack(record, folder):
    archive = Path(record["archive"])
    with archive.open("rb") as stream:
        sha = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha.update(chunk)
    if sha.hexdigest() != record["sha256"]:
        raise ValueError("Archive differs from the build record")
    with zipfile.ZipFile(archive) as zip_file:
        for entry in zip_file.infolist():
            name = entry.filename
            if "\\" in name or ":" in name or any(p in ("..", "", ".") for p in name.split("/")):
                raise ValueError("Invalid archive path")
        zip_file.extractall(folder)


def prepare(source, output):
    started = time.monotonic()
    output.mkdir(parents=True)
    records = {}
    for generation in "AB":
        for variant in "OAN":
            label = f"Review{generation}-{variant}"
            info = json.loads((source / (label + ".json")).read_text())
            if info["variant"] != variant or info["group"] != label.split("-")[0]:
                raise ValueError("Identity mismatch")
            records[label] = info
    if len({r["commit"] for r in records.values()}) != 1 or len({r["id"] for r in records.values()}) != 6:
        raise ValueError("Expected two fresh exports per subject on one revision")
    # Do not mix the staff validation profile or generation key with a reviewer's files.
    for label, info in records.items():
        home = output / "preflight" / label
        unpack(info, home)
        generation, text = probe(home)
        if generation != label[6]:
            raise ValueError("Stale internal study version")
        check_table(text)
        print(label, "216 exact triples", info["id"], flush=True)
    for panel, order in enumerate(("OAN", "NAO", "OAN", "NAO"), start=1):
        dest = output / (("auto" if panel <= 2 else "human") + str((panel - 1) % 2 + 1))
        dest.mkdir()
        shutil.copyfile(Path(__file__).with_name("review.py"), dest / "review.py")
        shutil.copyfile(Path(__file__).with_name("REVIEW.md"), dest / "REVIEW.md")
        keys = []
        for ix, (generation, variant) in enumerate(itertools.product("AB", order), start=1):
            label = f"Review{generation}-{variant}"
            shutil.copytree(output / "preflight" / label, dest / str(ix))
            keys.append(label)
        (dest / "questions.json").write_text(json.dumps(fixtures(panel)))
        (output / (dest.name + "-key.json")).write_text(json.dumps(keys))
    print(f"Setup incl. verification and 4 kits: {time.monotonic() - started:.3f} s")


def score(directory):
    key = json.loads((directory.parent / (directory.name + "-key.json")).read_text())
    trials = json.loads((directory / "times.json").read_text())["records"]
    questions = json.loads((directory / "questions.json").read_text())
    rows = reference()
    changes = {}
    for position, trial in enumerate(trials):
        i = trial["subject"] - 1
        if (i != position // len(TASKS) or trial["task"] != TASKS[position % len(TASKS)]
                or not math.isfinite(trial["seconds"]) or trial["seconds"] < 0):
            raise ValueError("Invalid task sequence or timing")
        label = key[i]
        variant = label[-1]
        question = questions[i]
        task, answer = trial["task"], trial["answer"]
        if task == "locate":
            passed = bool(answer.split()) and answer.split()[0].lower() == NAMES[variant].lower()
        elif task == "predict":
            passed = answer.split() == [rows[t] for t in question["held"]]
        elif task == "observe":
            passed = answer == " ".join(rows[t] for t in question["examples"])
        elif task == "change":
            passed = replacement(rows, question["target"], question["action"], answer)
        else:
            raise ValueError("Unknown task")
        result = "cap" if trial["seconds"] >= 3600 else ("ok" if passed else "failed")
        duration = min(trial["seconds"], 3600)
        if task == "change":
            runtime = trial.get("runtime_ok")
            if not isinstance(runtime, bool):
                result = "missing"
            elif runtime != passed:
                result = "inconclusive"
            changes[label] = (duration, result)
        print(directory.name, label, task, f"{duration:.3f}", result)
    if len(trials) != 24 or len(changes) != 6:
        raise ValueError("Panel incomplete")
    for generation in "AB":
        for left, right in ("OA", "AN", "ON"):
            name = "Review" + generation + "-"
            print(directory.name, generation, right + "/" + left, compare(changes[name + left], changes[name + right]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    modes = parser.add_subparsers(dest="mode", required=True)
    prepare_args = modes.add_parser("prepare")
    prepare_args.add_argument("source", type=Path)
    prepare_args.add_argument("output", type=Path)
    score_args = modes.add_parser("score")
    score_args.add_argument("panel", type=Path)
    args = parser.parse_args()
    if args.mode == "prepare":
        prepare(args.source.resolve(), args.output.resolve())
    else:
        score(args.panel.resolve())
