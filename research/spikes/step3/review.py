"""Offline study console. Keep this file and the question bank closed during timed reviews."""
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parent
TASKS = ["locate", "observe", "predict", "change"]
MAX_ANSWER = 512


def probe(folder):
    with tempfile.TemporaryDirectory(prefix="pa-review-") as profile:
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("STEAM", "RANKED__", "PA_"))}
        env.update(APPDATA=profile, LOCALAPPDATA=profile)
        log = Path(profile) / "review.log"
        process = subprocess.run([folder / "PrecisionArena.exe", "--headless", "--log-file", log, "--", "--review-table"],
                                 cwd=profile, env=env, timeout=45, capture_output=True)
        text = log.read_text(encoding="utf-8")
        result = re.findall(r"^PA_TABLE ([AB]) ([0-5]{648})$", text, re.M)
        if process.returncode or len(result) != 1 or "ERROR:" in text:
            raise RuntimeError("Invalid headless observation")
        return result[0]


def valid_change(text, target, action, submitted):
    # Only the synthetic display consumer accepts an alternate table. The executable and warnings never read it.
    index = int(target, 6)
    original = text[2::3]
    return (len(original) == 216 and action != original[index] and any(x >= "2" for x in target)
            and submitted == original[:index] + action + original[index+1:])


def main(args):
    path = ROOT / "times.json"
    questions = json.loads((ROOT / "questions.json").read_text())
    state = json.loads(path.read_text()) if path.exists() else {"subject": 0, "task": None, "records": []}
    current, task = state["subject"], state["task"]
    if args and args[0] != "status":
        messages = []
        if args[0] == "next" and task is None and current < len(questions):
            current += 1
            task = TASKS[0]
        elif task and args[0] == task:
            q = questions[current-1]
            elapsed = time.monotonic() - state["start"]
            answer = " ".join(args[1:])
            if task == "observe":
                _, table = probe(ROOT / str(current))
                state["table"] = table
                answer = " ".join(table[int(v, 6)*3:][:3] for v in q["examples"])
                for key, row in zip(q["examples"], answer.split()):
                    print(key, "->", row)
                elapsed = time.monotonic() - state["start"]
            if not math.isfinite(elapsed) or elapsed < 0:
                raise ValueError("Invalid timing")
            record = dict(subject=current, task=task, seconds=elapsed, answer=answer)
            if len(answer) > MAX_ANSWER:
                # A truncated prefix could still contain a correct filename.
                record.update(answer="", invalid=f"Answer exceeds {MAX_ANSWER} characters")
            elif not answer.strip():
                record.update(answer="", invalid="Empty answer")
            if task == "change":
                table = state.pop("table")
                target = q["target"]
                ok = valid_change(table, target, q["action"], record["answer"])
                record["runtime_ok"] = ok
                i = int(target, 6)
                messages.append(f"synthetic input {target} warning before/after {any(x >= '2' for x in target)} "
                                f"action {table[3*i+2]} -> {answer[i] if ok else 'invalid'} 215 controls {ok}")
            state["records"].append(record)
            messages.append(f"Recorded {task} {elapsed:.3f}s" + (" capped" if elapsed >= 3600 else ""))
            if "invalid" in record:
                messages.append(f"{record['invalid']}. This counts as your submission.")
            task = None if task == "change" else TASKS[TASKS.index(task)+1]
        else:
            raise ValueError("Out of sequence. Use status.")
        state.update(subject=current, task=task, start=time.monotonic())
        temp = path.with_suffix(".tmp")
        temp.write_text(json.dumps(state, indent=2))
        temp.replace(path)
        for message in messages:
            print(message)
    print("Subject", current, "task", task or ("done" if current == len(questions) else "next"))
    if current:
        q = questions[current-1]
        if task == "locate":
            print("Identify the project binary deciding the repair recommendation for folder", current)
        if task == "predict":
            print("Held out:", *q["held"])
        if task == "change":
            print("Change", q["target"], "to action", q["action"], "in the synthetic display. Keep the other 215 unchanged.")


if __name__ == "__main__":
    main(sys.argv[1:])
