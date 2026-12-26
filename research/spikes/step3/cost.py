"""Run internal Windows x64 game copies. Only the explicit 'foreground' mode requests a visible window."""
import argparse
from contextlib import nullcontext
import ctypes
import itertools
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time

from study import unpack

ROOT = Path(__file__).resolve().parents[3]
ORDERS = {"B1": "OAN", "B2": "NAO", "B3": "ANO", "B4": "ONA", "channel": "AON", "wss": "NOA"}
RANKED = ("channel", "wss")
READER = ROOT / "tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll"


def schedule(mode):
    if mode in ("startup", "control"):
        return [(v, mode, 0) for order in ["OAN", *itertools.permutations("OAN")] for v in order]
    if mode == "single":
        return [(v, mode, 1) for v in "OAN"]
    return [(v, test, 3 if test in RANKED else 11 if test == "B1" else 4)
            for test, order in ORDERS.items() for v in order if mode == "foreground" or test in RANKED]


def summary(values):
    ordered = sorted(values)
    return {"n": len(ordered), **{"p" + str(p): ordered[math.ceil(len(ordered) * p / 100) - 1] for p in [50, 95, 99]},
            "max": ordered[-1]}


def compare_frames(base, candidate):
    return candidate <= 6940, 100 * candidate <= 105 * base


def require(condition, message):
    if not condition:
        raise ValueError(message)


def validate_kit(config, build, pin):
    require(re.fullmatch("[0-9a-f]{64}", pin) and pin != "0"*64 and
            config == dict(host="127.0.0.1", port=7443, pin=pin, buildId=build), "Wrong local Ranked target")


def power():
    # ACLineStatus is byte zero of SYSTEM_POWER_STATUS. Do not alter the machine's current plan.
    status = (ctypes.c_ubyte * 12)()
    require(ctypes.windll.kernel32.GetSystemPowerStatus(status) and status[0] == 1, "Reference PC needs AC power")
    plan = subprocess.check_output(["powercfg", "/getactivescheme"], text=True).strip()
    require("(Turbo)" in plan, "Reference PC needs the Turbo power plan")
    return plan


def validate_display(env, shots, test):
    require(env["windowMode"] == "Fullscreen" and env["maxFps"] == 0
            and env["vsync"] == ("Disabled" if test == "B2" else "Enabled")
            and env["windowSize"] == "2560x1600" and abs(env["refreshHz"] - 240) < 1
            and env["adapter"] == "NVIDIA GeForce RTX 5070 Ti Laptop GPU"
            and env["renderingDriver"] == "opengl3", "Reference display mismatch")
    require(shots["awaitingPostDraw"] == 0 and shots["callbackToPostDrawUs"]["count"] == 1,
            "Incomplete render submission")


def extract_start(text, variant, count):
    lines = re.findall(r"^STUDY START (\d+) (-?\d+) (\d+) (\d+) (\w+)$", text, re.M)
    require(len(lines) == 1 and re.findall(r"^STUDY DONE (\d+)$", text, re.M) == [str(count)]
            and "STUDY ERROR" not in text, "Missing study result")
    menu, check, steady, peak, claim = lines[0]
    require(claim == ("files_match" if variant == "N" else "none"), "Unexpected claim")
    require(int(check) > 0 if variant == "N" else int(check) == -1, "Missing or unexpected checker")
    by_stage, frames = {}, {}
    for stage, frame, ticks in re.findall(r"^STUDY WORK (\w+) (\d+) (\d+)$", text, re.M):
        by_stage.setdefault(stage, []).append(int(ticks) / 10)
        frames[frame] = frames.get(frame, 0) + int(ticks)
    require("menu" in by_stage and len(by_stage.get("init", [])) == len(by_stage.get("teardown", [])) == 1,
            "Missing or repeated initialization or teardown")
    return dict(menuMs=int(menu), checkUs=int(check), steady=int(steady), peak=int(peak), claim=claim, workUs=by_stage,
                touchedUs=[n/10 for n in frames.values()])


def validate_reports(reports, test, foreground):
    require(len(reports) == (1 if test == "single" else 11 if test == "B1" else 3 if test in RANKED else 4),
            "Wrong number of reports")
    for index, r in enumerate(reports):
        shots, env = r["shots"], r["environment"]
        rules = "chaos" if test in RANKED else "static" if test == "B1" and index < 6 else "moving"
        require(r["terminal"] == "completed" and r["rulesetId"] == rules + "_click_v1", "Round or mode mismatch")
        require(shots["submitted"] == shots["resolved"] == 1 and not shots["unresolved"]
                and not shots["pendingOverflow"] and not shots["rejected"], "Shot count failed")
        evidence = r["input"]
        require(evidence["routerSubmitted"] == 1 and not evidence["routerIgnoredOutsideArena"]
                and r["frames"]["intervalUs"]["count"] > 0 and r["pumps"]["durationUs"]["count"] > 0
                and shots["callbackToDecisionUs"]["count"] == 1, "Missing frame/input evidence")
        samples = test in ("B3", "B4")
        require(env["buildKind"] == "release" and env["diagnostics"] == ("samples" if samples else "timing")
                and env["inputAccumulation"] == ("off-during-rounds" if test == "B4" else "default")
                and env["sensitivityHundredths"] == 100 and env["cursorLook"] == "ring" and not env["cursorTrail"],
                "Inconsistent diagnostics or settings")
        if samples:
            require(evidence["consistent"] is True and evidence["tapPresses"] == 1
                    and evidence["press"]["total"] == evidence["release"]["total"] == 1
                    and not any(evidence[k]["dropped"] for k in ("press", "release", "motion"))
                    and len(r["samples"]) == evidence["stored"], "Dropped or inconsistent input")
        else:
            require(r["samples"] is None and evidence["stored"] == 0, "Unexpected input samples")
        if foreground:
            validate_display(env, shots, test)


def watch_client(args, cwd, env, timeout, path):
    """Sample Windows working-set counters on the launcher's own game once per second."""
    class ProcessMemoryCounters(ctypes.Structure):
        _fields_ = [("size", ctypes.c_uint32), ("pageFaults", ctypes.c_uint32),
                    ("peak", ctypes.c_size_t), ("current", ctypes.c_size_t),
                    ("quotaAndPagefile", ctypes.c_size_t * 6)]

    counters = ProcessMemoryCounters()
    size = counters.size = ctypes.sizeof(counters)
    read = ctypes.WinDLL("kernel32", use_last_error=True).K32GetProcessMemoryInfo
    read.argtypes = [ctypes.c_void_p, ctypes.POINTER(ProcessMemoryCounters), ctypes.c_uint32]
    peak = 0
    start = time.monotonic()
    with path.open("x", encoding="ascii") as output, subprocess.Popen(
            args, cwd=cwd, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            creationflags=subprocess.CREATE_NO_WINDOW) as client:
        output.write("ms,workingSetBytes,peakBytes\n")
        try:
            while True:
                try:
                    code = client.wait(timeout=1)
                    break
                except subprocess.TimeoutExpired:
                    elapsed = time.monotonic() - start
                    if elapsed >= timeout:
                        raise
                # CPython already owns this handle. No process lookup or sampling of other apps.
                if not read(int(client._handle), ctypes.byref(counters), size):
                    code = client.poll()
                    if code is not None:
                        break
                    raise ctypes.WinError(ctypes.get_last_error())
                output.write(f"{round(elapsed * 1000)},{counters.current},{counters.peak}\n")
                peak = max(peak, counters.peak)
        finally:
            if client.poll() is None:
                client.kill()
    require(peak > 0, "No session memory samples")
    return code, peak


def launch(folder, game, variant, test, count, foreground):
    folder.mkdir()
    data = folder / "profile" / "Godot" / "app_userdata" / "Precision Arena"
    data.mkdir(parents=True)
    (data / "practice_history_v1.json").write_text('{"schemaVersion":1,"summaries":[]}', encoding="ascii")
    if foreground:
        (data / "settings.cfg").write_text("[display]\nfullscreen=true\n")
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("STEAM", "RANKED__", "PA_", "PRECISION_ARENA_STEAMWORKS"))}
    env.update(APPDATA=str(folder / "profile"), LOCALAPPDATA=str(folder / "profile"))
    args = [game / "PrecisionArena.exe", "--log-file", folder / "game.log"]
    args += ["--fullscreen"] if foreground else ["--headless", "--max-fps", "240"]
    if test == "control":
        args += ["--quit-after", "120"]
    else:
        env["PA_COST_RUN"] = test
        if test == "B2":
            args += ["--disable-vsync"]
        args += ["--", "--diagnostics=samples" if test in ("B3", "B4") else "--diagnostics"]
        if test == "B4":
            args += ["--input-accumulation=off-during-rounds"]
    started = time.monotonic()
    cwd = game if test in RANKED else folder
    timeout = count * 75 + 55
    if foreground:
        code, session_peak = watch_client(args, cwd, env, timeout, folder / "memory.csv")
    else:
        code = subprocess.run(args, cwd=cwd, env=env, capture_output=True, timeout=timeout,
                              creationflags=subprocess.CREATE_NO_WINDOW).returncode
    elapsed = round((time.monotonic() - started) * 1000, 2)
    log = (folder / "game.log").read_text(encoding="utf-8")
    require(code == 0 and "M2 OK" in log and "ERROR:" not in log and "leaked at exit" not in log,
            "Review local game log in " + str(folder))
    if test == "control":
        marker = "Package check: files_match" if variant == "N" else "Protection: unprotected (none)"
        require(marker in log and "STUDY" not in log, "Unexpected control profile")
        return dict(wallMs=elapsed)
    result = extract_start(log, variant, count)
    if foreground:
        result["sessionPeak"] = session_peak
    if count:
        paths = sorted((data / "diagnostics").glob("*.json"))
        reports = [json.loads(p.read_text(encoding="utf-8")) for p in paths]
        validate_reports(reports, test, foreground)
        if test in RANKED:
            require(len(result["workUs"].get("signin", [])) == 1, "Missing Ranked claim timing")
        else:
            require(len(result["workUs"].get("begin", [])) == len(result["workUs"].get("end", [])) == count,
                    "Missing practice hook samples")
        for index, path in enumerate(paths):
            if index or test == "single":
                dest = folder.parent / "measured" / f"{test}-{variant}"
                dest.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(path, dest / path.name)
    result["wallMs"] = elapsed
    return result


def run_set(source, mode, output, cert, plan_only=False):
    output.mkdir(parents=True)
    kind = "Control" if mode == "control" else "Cost"
    if mode in ("foreground", "ranked"):
        from loopback import check_sdk, EXE, HOST, disposable
        require(cert.is_file() and EXE.is_file() and READER.is_file(), "Missing certificate, server or DevTools")
        check_sdk(HOST / "steam_api64.dll")
        pin = cert.with_name("pin.txt").read_text().strip()
    games, records = {}, {}
    for v in "OAN":
        info = json.loads((source / f"{kind}-{v}.json").read_text())
        require(info["variant"] == v and info["group"] == kind, "Mismatched build")
        records[v] = info
        games[v] = output / v
        unpack(info, games[v])
        if mode in ("foreground", "ranked"):
            validate_kit(json.loads((games[v] / "ranked_server.json").read_text()), info["id"], pin)
            check_sdk(games[v] / "steam_api64.dll")
            require((games[v] / "steam_appid.txt").read_text().strip() == "480", "Wrong test app")
    require(len({r["commit"] for r in records.values()}) == 1
            and len({r["id"] for r in records.values()}) == 3, "Mixed source revisions or repeated build")
    plan = schedule(mode)
    scheme = power() if mode == "foreground" else None
    if plan_only:
        for variant, test, count in plan:
            print(test, variant, records[variant]["id"], count, "rounds")
        print("Verified", len(plan), "launches,", sum(n for _, _, n in plan), "rounds. No game or host started.")
        return
    (output / "run.json").write_text(json.dumps(dict(mode=mode, power=scheme, builds=records), indent=2))
    results = []
    for test, group in itertools.groupby(enumerate(plan), key=lambda item: item[1][1]):
        host = nullcontext()
        if test in RANKED:
            host = disposable(output, cert, test, records)
        with host:
            for index, (v, _, count) in group:
                name = f"{index+1:02d}-{test}-{v}"
                print("Starting", name, records[v]["id"], flush=True)
                if scheme:
                    require(power() == scheme, "Power changed before " + name)
                metrics = launch(output / name, games[v], v, test, count, mode == "foreground")
                if scheme:
                    require(power() == scheme, "Power changed during " + name)
                results.append(dict(index=index+1, variant=v, test=test, warmup=not count and index < 3, **metrics))
                (output / "results.json").write_text(json.dumps(results, indent=2))
                print(name, "PASS", metrics.get("menuMs"), metrics.get("claim"), flush=True)
    if mode in ("single", "ranked", "foreground"):
        subprocess.run(["dotnet", READER, "baseline-report", output / "measured", "--out", output / "baseline.md"], check=True)
    print("COMPLETED", mode, len(results), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=("startup", "control", "single", "ranked", "foreground"))
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--certificate", type=Path)
    parser.add_argument("--plan-only", action="store_true")
    opts = parser.parse_args()
    if opts.mode in ("ranked", "foreground") and not opts.certificate:
        parser.error("--certificate is required for local Ranked")
    if opts.plan_only:
        with tempfile.TemporaryDirectory() as temp:
            run_set(opts.source.resolve(), opts.mode, Path(temp) / "preflight", opts.certificate, True)
    else:
        run_set(opts.source.resolve(), opts.mode, opts.output.resolve(), opts.certificate)
