"""Own the test host lifetime. Keep raw Steam output, account IDs and the database out of reports."""
from contextlib import closing, contextmanager, ExitStack
import json
import os
from pathlib import Path
import re
import signal
import socket
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "nativeaot_steam"))
from run import Admissions, HOST, check_sdk, require

EXE = HOST / "PrecisionArena.Server.exe"


def verify(db, test, records, env):
    with closing(sqlite3.connect(db.as_uri() + "?mode=ro", uri=True)) as con:
        rows = con.execute("""SELECT build_id,transport,terminal,protection_status,protocol_version,count(*)
                              FROM rounds GROUP BY 1,2,3,4,5 ORDER BY 1""").fetchall()
    expected = sorted((info["id"], test, "completed", "files_match" if v == "N" else "none", 3, 3)
                      for v, info in records.items())
    require(len(expected) == 3 and rows == expected, "Wrong Ranked build, round count, claim, protocol or transport")
    audit = subprocess.run([EXE, "admin", "verify", "all"], env=env, cwd=HOST, capture_output=True,
                           timeout=45, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
    require(not audit.returncode and re.search(r"(?m)^checked=9 failed=0$", audit.stdout), "Replay verification failed")
    return rows


@contextmanager
def disposable(output, cert, test, records):
    require(test in ("channel", "wss"), "Expected a Ranked transport")
    check_sdk(HOST / "steam_api64.dll")
    with ExitStack() as scope:
        private = scope.enter_context(tempfile.TemporaryDirectory(dir=output))
        db = Path(private) / "isolated.sqlite"
        env = {k: v for k, v in os.environ.items()
               if not k.upper().startswith(("STEAM", "RANKED__", "PA_", "PRECISION_ARENA_STEAMWORKS"))}
        env.update(Ranked__ListenAddress="127.0.0.1", Ranked__Port="7443",
                   Ranked__CertificatePath=str(cert.resolve(strict=True)), Ranked__DatabasePath=str(db))
        if test == "wss":
            # The established pre-bind fallback. Advertise an unused local channel, never drop a live round.
            idle = scope.enter_context(socket.socket(socket.AF_INET, socket.SOCK_DGRAM))
            idle.bind(("127.0.0.1", 0))
            env["Ranked__ChannelAdvertisedPort"] = str(idle.getsockname()[1])
        events = Admissions()
        server = subprocess.Popen([EXE], cwd=HOST, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                  text=True, errors="replace", creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
        reader = threading.Thread(target=events.watch, args=(server.stdout,), daemon=True)
        reader.start()
        try:
            for _ in range(100):
                if events.connected.wait(0.5) or server.poll() is not None:
                    break
            require(events.connected.is_set() and server.poll() is None, "Local Steam server did not log on")
            print(test, "host ready", flush=True)
            yield
            for _ in range(50):
                if events.released == 3:
                    break
                time.sleep(0.1)
            require(server.poll() is None and events.connected.is_set() and not events.replaced
                    and events.admitted == events.released == 3, "Unexpected Steam session counts")
        finally:
            if server.poll() is None:
                try:
                    server.send_signal(signal.CTRL_BREAK_EVENT)
                    server.wait(timeout=15)
                except (OSError, subprocess.TimeoutExpired):
                    server.terminate()
                    server.wait(timeout=8)
            reader.join(timeout=3)
            server.stdout.close()
        require(server.returncode == 0, "Local server failed to shut down normally")
        rows = verify(db, test, records, env)
        counts = dict(admitted=events.admitted, released=events.released, checked=9, failed=0, rounds=rows,
                      hostExit=server.returncode)
        (output / f"{test}-audit.json").write_text(json.dumps(counts, indent=2))
    print(test, "9 completed and verified, disposable store removed", flush=True)
