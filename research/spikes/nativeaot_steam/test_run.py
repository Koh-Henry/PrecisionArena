import io
from contextlib import redirect_stdout
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import run


class HostExit(unittest.TestCase):
    def test_only_orderly_zero_exit_can_pass_even_with_good_counts_and_stats(self):
        for timeout, code in ((False, 0), (False, 1), (True, 0)):
            with self.subTest(timeout=timeout, code=code):
                self.check_matrix(timeout, code)

    def check_matrix(self, timeout, code):
        folder = tempfile.TemporaryDirectory(dir=Path(__file__).parent)
        self.addCleanup(folder.cleanup)
        root = Path(folder.name)
        build = "20261225T000000Z"
        (root / "artifacts/spikes/aot-steam" / build).mkdir(parents=True)
        (root / "pin.txt").write_text("a"*64)
        (root / "ranked-dev.pfx").touch()
        output = io.StringIO()
        with (patch.object(run, "ROOT", root), patch.object(run, "HOST", root),
              patch.object(run, "os") as system, patch.object(run, "subprocess") as processes,
              patch.object(run, "check_sdk"), patch.object(run, "exercise", return_value=True),
              patch.object(run, "signal"), patch.object(run.time, "sleep"),
              patch("sys.argv", ["run.py", build, str(root), "--live"]), redirect_stdout(output)):
            system.name = "nt"
            system.environ = {"PRECISION_ARENA_STEAMWORKS": str(root), "PATH": ""}
            system.pathsep = ";"
            processes.TimeoutExpired = subprocess.TimeoutExpired
            host = processes.Popen.return_value
            host.stdout = ["Steam game server logged on"] + ["Player 1 signed in", "Player 1 disconnected"] * 4
            host.poll.return_value = None
            host.wait.side_effect = [subprocess.TimeoutExpired("host", 8), code] if timeout else [code]
            host.returncode = code
            stats = processes.run.return_value
            stats.returncode = 0
            stats.stdout = "players=1 blocked=0 completed=0 aborted=0 invalidated=0 replays=0 eligible=0"
            if timeout or code:
                self.assertRaisesRegex(RuntimeError, "shut down normally", run.main)
                self.assertNotIn("PASS:", output.getvalue())
            else:
                run.main()
                self.assertIn("PASS:", output.getvalue())
            self.assertEqual(["admin", "stats"], processes.run.call_args.args[0][-2:])
            self.assertEqual(int(timeout), host.terminate.call_count)
            self.assertEqual(2 if timeout else 1, host.wait.call_count)
