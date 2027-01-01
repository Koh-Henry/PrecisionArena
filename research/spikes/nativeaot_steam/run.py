"""Explicit local Steam test. Only the packaged client and the existing server contact Steam."""
import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import tempfile
import threading
import time

ROOT = Path(__file__).resolve().parents[3]
HOST = ROOT / "server/PrecisionArena.Server/bin/Release/net10.0"
SDK_HASH = "e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d"
DEADLINE = 85


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def check_sdk(path):
    require(hashlib.sha256(path.read_bytes()).hexdigest() == SDK_HASH, "Wrong Steam SDK library")


def stop_host(host, timeout, terminate_timeout):
    """Return whether cleanup forced termination, even if the final exit code is zero."""
    if host.poll() is None:
        try:
            host.send_signal(signal.CTRL_BREAK_EVENT)
            host.wait(timeout=timeout)
        except (OSError, subprocess.TimeoutExpired):
            host.terminate()
            host.wait(timeout=terminate_timeout)
            return True
    return False


class Admissions:
    """Keep only counts from the host. Its raw output includes private Steam IDs."""

    def __init__(self):
        self.connected = threading.Event()
        self.admitted = 0
        self.released = 0
        self.replaced = False

    def watch(self, stream):
        for line in stream:
            if "Steam game server logged on" in line:
                self.connected.set()
            elif "Steam game server logged off" in line:
                self.connected.clear()
            elif re.search(r"Player \d+ signed in again", line):
                self.replaced = True
            elif re.search(r"Player \d+ signed in", line):
                self.admitted += 1
            elif re.search(r"Player \d+ disconnected", line):
                self.released += 1


def trial(folder, variant, mode, run, env, host, events, label=""):
    variant_name = variant + label
    print(f"{variant} {mode}", flush=True)
    ack = run / f"{variant_name}-{mode}.ack"
    log = run / f"{variant_name}-{mode}.log"
    user = run / f"{variant_name}-{mode}-profile"
    user.mkdir()
    start = time.monotonic()
    counts = (events.admitted, events.released)
    trial_env = dict(env, APPDATA=str(user), PA_PROBE_CASE=mode,
                     PA_PROBE_DISCONNECTED=str(ack), PA_PROBE_BUILD=run.name + "-" + variant)
    with subprocess.Popen([folder / "SteamProbe.exe", "--headless", "--log-file", log],
                          cwd=folder, env=trial_env, stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL) as game:
        while game.poll() is None:
            if time.monotonic() - start > DEADLINE or host.poll() is not None:
                game.kill()
                raise RuntimeError("Probe exceeded deadline or lost server")
            if mode == "pair" and events.released == counts[1] + 1 and not ack.exists():
                # The host logs disconnect just before queuing EndAuthSession on its pump.
                time.sleep(0.5)
                ack.touch()
            time.sleep(0.05)

    time.sleep(0.5)
    lines = [line[6:] for line in log.read_text(encoding="utf-8").splitlines()
             if re.fullmatch(r"PROBE [a-zA-Z0-9_ -]+", line) and not re.search(r"\d{10}", line)]
    delta = (events.admitted - counts[0], events.released - counts[1])
    print("  " + " | ".join(lines))
    print(f"  exit={game.returncode} server admits/disconnects={delta} elapsed={time.monotonic()-start:.2f}s", flush=True)
    if variant not in lines or events.replaced or not events.connected.is_set():
        return False
    if mode == "missing":
        return game.returncode == 5 and "startup missingRuntime" in lines and delta == (0, 0)
    stages = [re.sub(r" \d+ms$", "", line) for line in lines]
    if mode == "wrong":
        return (game.returncode == 6 and "signin pinMismatch" in lines and delta == (0, 0)
                and "1 sdk-local" in stages and "1 ticket-ready" in stages and "1 cancel-requested" in stages)
    return (game.returncode == 0 and delta == (2, 2) and "same-account" in lines and "host-released" in lines
            and all(stages.count(f"{i} {stage}") == 1 for i in (1, 2)
                    for stage in ("sdk-local", "ticket-ready", "welcome-matched", "cancel-requested", "disposed")))


def exercise(build, run, env, host, events, sdk):
    ok = True
    for variant in ("ordinary", "nativeaot"):
        folder = build / variant
        check_sdk(sdk)
        missing = run / (variant + "-missing")
        shutil.copytree(folder, missing, ignore=shutil.ignore_patterns("steam_api64.dll"))
        (missing / "steam_appid.txt").write_bytes(b"480")
        for mode in ("missing", "wrong", "pair"):
            if mode == "wrong":
                shipping = folder / "steam_api64.dll"
                if not shipping.exists():
                    shutil.copyfile(sdk, shipping)
                check_sdk(shipping)
                (folder / "steam_appid.txt").write_bytes(b"480")
            ok &= trial(missing if mode == "missing" else folder, variant, mode, run, env, host, events)
        if not ok:
            if variant == "nativeaot":
                trial(build / "ordinary", "ordinary", "pair", run, env, host, events, "-recheck")
            break
    return ok

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build")
    parser.add_argument("certificate_dir", type=Path)
    parser.add_argument("--live", required=True, action="store_true")
    args = parser.parse_args()
    require(os.name == "nt" and re.fullmatch(r"\d{8}T\d{6}Z", args.build), "Expected a Windows export ID")
    build = ROOT / "artifacts/spikes/aot-steam" / args.build
    run = build / time.strftime("live-%Y%m%dT%H%M%SZ", time.gmtime())
    run.mkdir()
    print(f"{build.name}/{run.name}", flush=True)
    pin = (args.certificate_dir / "pin.txt").read_text().strip()
    require(re.fullmatch("[0-9a-f]{64}", pin) and pin != "0"*64, "Invalid public pin")
    cert = (args.certificate_dir / "ranked-dev.pfx").resolve(strict=True)
    sdk = Path(os.environ["PRECISION_ARENA_STEAMWORKS"]) / "win64/steam_api64.dll"
    check_sdk(sdk)
    check_sdk(HOST / "steam_api64.dll")
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("RANKED__", "PA_PROBE_", "STEAM"))}
    env.pop("PRECISION_ARENA_STEAMWORKS", None)
    env["PATH"] = os.pathsep.join(p for p in env["PATH"].split(os.pathsep)
                                  if p and not (Path(p.strip('"')) / "steam_api64.dll").is_file())
    events = Admissions()
    command = [HOST / "PrecisionArena.Server.exe"]
    with tempfile.TemporaryDirectory(dir=run) as private:
        server_env = dict(env, Ranked__ListenAddress="127.0.0.1", Ranked__Port="7443",
                          Ranked__CertificatePath=str(cert), Ranked__DatabasePath=str(Path(private) / "probe.sqlite"))
        host = subprocess.Popen(command, cwd=HOST, env=server_env, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True, errors="replace",
                                creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
        reader = threading.Thread(target=events.watch, args=(host.stdout,), daemon=True)
        reader.start()
        try:
            for _ in range(90):
                if events.connected.wait(0.5) or host.poll() is not None:
                    break
            require(events.connected.is_set() and host.poll() is None, "No Steam server logon")
            print("Server logged on", flush=True)
            time.sleep(0.8)
            ok = exercise(build, run, dict(env, PA_PROBE_PIN=pin), host, events, sdk)
        finally:
            forced = stop_host(host, timeout=8, terminate_timeout=5)
            reader.join(timeout=2)
            print(f"Server exit={host.returncode}, forced={forced}, admitted={events.admitted}, disconnected={events.released}")
        stats = subprocess.run(command + ["admin", "stats"], cwd=HOST, env=server_env, capture_output=True, text=True)
        counts = re.search(r"players=(\d+) blocked=0 completed=0 aborted=0 invalidated=0 replays=0 eligible=0", stats.stdout)
        require(stats.returncode == 0 and counts, "Could not confirm empty round and replay tables")
        print(counts[0])
        require(not forced and host.returncode == 0, "Local server failed to shut down normally")
        require(ok and counts[1] == "1" and events.admitted == events.released == 4, "Live matrix did not pass")
    print("PASS: paired sign-ins and both negative controls for both exports")


if __name__ == "__main__":
    main()
