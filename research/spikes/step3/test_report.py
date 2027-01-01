import io
import json
from contextlib import closing, redirect_stdout
from pathlib import Path
import sqlite3
import tempfile
import unittest
from unittest.mock import patch

import loopback
from cost import expected_rounds, schedule, validate_reports
from report import gameplay, report


def histogram(value, upper, count=1):
    return dict(count=count, sum=count*value, min=value, max=value, buckets=[[upper, count]])


def capture(test, frame_us=4000, index=0):
    samples = test in ("B3", "B4")
    rules = "chaos" if test in ("channel", "wss") else "static" if test == "B1" and index < 6 else "moving"
    intervals = 60_000_000 // frame_us
    env = dict(buildKind="release", diagnostics="samples" if samples else "timing",
               inputAccumulation="off-during-rounds" if test == "B4" else "default",
               sensitivityHundredths=100, cursorLook="ring", cursorTrail=False, windowMode="Fullscreen",
               maxFps=0, vsync="Disabled" if test == "B2" else "Enabled", windowSize="2560x1600",
               refreshHz=240, adapter="NVIDIA GeForce RTX 5070 Ti Laptop GPU", renderingDriver="opengl3")
    shots = dict(submitted=1, resolved=1, unresolved=0, pendingOverflow=0, rejected=0, awaitingPostDraw=0,
                 callbackToDecisionUs=histogram(30, 40), callbackToPostDrawUs=histogram(40, 50))
    evidence = dict(routerSubmitted=1, routerIgnoredOutsideArena=0, stored=0)
    if samples:
        evidence.update(consistent=True, tapPresses=1, stored=2, motion=dict(total=0, dropped=0),
                        press=dict(total=1, dropped=0), release=dict(total=1, dropped=0))
    return dict(roundId=index+1, terminal="completed", rulesetId=rules + "_click_v1", shots=shots, environment=env,
                frames=dict(intervalUs=histogram(frame_us, frame_us//100*100+100, intervals),
                            processUs=histogram(300, 310, intervals+1)),
                pumps=dict(durationUs=histogram(50, 60, intervals+1)), input=evidence,
                samples=[[1, 10000000, 960, 540], [2, 10000001, 960, 540]] if samples else None)


class Captures(unittest.TestCase):
    def test_capture_needs_a_full_round_and_one_process_and_pump_per_frame(self):
        r = capture("single")
        validate_reports([r], "single", False)
        for intervals, processes, pumps in ((1, 1, 1), (1, 2, 2), (15000, 15000, 15001), (15000, 15001, 1)):
            with self.subTest(intervals=intervals, processes=processes, pumps=pumps):
                r["frames"] = dict(intervalUs=histogram(4000, 4100, intervals), processUs=histogram(300, 310, processes))
                r["pumps"]["durationUs"] = histogram(50, 60, pumps)
                self.assertRaises(ValueError, validate_reports, [r], "single", False)

    def test_frame_counts_bounds_and_elapsed_time_must_agree(self):
        for change in (dict(sum=4_000), dict(sum=120_000_000), dict(buckets=[[4100, 14999]]),
                       dict(buckets=[[8000, 15000]]), dict(max=4100)):
            with self.subTest(change=change):
                r = capture("single")
                r["frames"]["intervalUs"].update(change)
                self.assertRaises(ValueError, validate_reports, [r], "single", False)

    def test_click_with_or_without_motion_and_exact_per_kind_accounting(self):
        for test in ("B3", "B4"):
            reports = [capture(test, index=i) for i in range(4)]
            validate_reports(reports, test, True)
            r = reports[-1]
            r["samples"].append([0, 10000002, 961, 541])
            r["input"]["stored"] = 3
            r["input"]["motion"]["total"] = 1
            validate_reports(reports, test, True)
            r["input"]["motion"].update(total=2, dropped=1)
            self.assertRaises(ValueError, validate_reports, reports, test, True)
            r["input"]["motion"].update(total=0, dropped=0)
            for kinds in ([], [1, 1], [2, 2], [0, 2], [1, 3], [1, 2, 0]):
                with self.subTest(test=test, kinds=kinds):
                    r["samples"] = [[kind, 10000000, 960, 540] for kind in kinds]
                    r["input"]["stored"] = len(kinds)
                    self.assertRaises(ValueError, validate_reports, reports, test, True)


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data))


def batch(root, mode):
    write(root / "run.json", dict(mode=mode, power="test" if mode == "foreground" else None,
                                  builds={"N": {"id": "b"}, "O": {"id": "c"}, "A": {"id": "a"}}))
    for transport in ("channel", "wss"):
        rows = [["a", transport, "completed", "none", 3, 3], ["b", transport, "completed", "files_match", 3, 3],
                ["c", transport, "completed", "none", 3, 3]]
        write(root / f"{transport}-audit.json", dict(admitted=3, released=3, checked=9, failed=0, rounds=rows, hostExit=0))
    results = []
    for i, (v, test, count) in enumerate(schedule(mode), 1):
        results.append(dict(index=i, variant=v, test=test, warmup=False, menuMs=500, checkUs=100, steady=1000,
                            peak=1200, sessionPeak=1300, wallMs=65000*count, workUs={"menu": [50]}, touchedUs=[50]))
        frame_us = {"B3": dict(O=5000, A=5250, N=5251), "B4": dict(O=6939, A=6940, N=6941)}.get(test, {}).get(v, 4000)
        for j in range(count):
            r = capture(test, frame_us, j)
            name = f"{j:02d}.json"
            write(root / f"{i:02d}-{test}-{v}" / "profile/Godot/app_userdata/Precision Arena/diagnostics" / name, r)
            if j:
                write(root / "measured" / f"{test}-{v}" / name, r)
    write(root / "results.json", results)
    return results


class SavedReports(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(dir=Path(__file__).parent)
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def test_report_scores_absolute_and_relative_limits_independently(self):
        batch(self.root, "foreground")
        with redirect_stdout(io.StringIO()):
            report(self.root, "foreground")
        groups = json.loads((self.root / "summary.json").read_text())["groups"]
        absolute = groups["B4/moving_click_v1"]
        self.assertEqual({"O": True, "A": True, "N": False}, absolute["absolute"])
        self.assertTrue(absolute["relative"]["N/O"]["passed"])
        relative = groups["B3/moving_click_v1"]
        self.assertTrue(relative["absolute"]["N"])
        self.assertTrue(relative["relative"]["A/O"]["passed"])
        self.assertFalse(relative["relative"]["N/O"]["passed"])
        self.assertTrue(relative["relative"]["N/A"]["passed"])

    def test_saved_ranked_audits_require_exact_rows_and_normal_exit(self):
        results = batch(self.root, "ranked")
        groups = gameplay(self.root, results, "ranked")
        self.assertEqual({"channel/chaos_click_v1", "wss/chaos_click_v1"}, set(groups))
        self.assertTrue(all("absolute" not in g and "relative" not in g for g in groups.values()))
        path = self.root / "wss-audit.json"
        original = path.read_text()
        for column, value in enumerate(("other", "channel", "aborted", "none", 2, 2)):
            with self.subTest(column=column):
                audit = json.loads(original)
                audit["rounds"][1][column] = value
                write(path, audit)
                self.assertRaises(ValueError, gameplay, self.root, results, "ranked")
        for change in (dict(admitted=2), dict(released=2), dict(checked=8), dict(failed=1),
                       dict(hostExit=1), dict(hostExit=False)):
            with self.subTest(change=change):
                write(path, dict(json.loads(original), **change))
                self.assertRaises(ValueError, gameplay, self.root, results, "ranked")
        audit = json.loads(original)
        del audit["hostExit"]
        write(path, audit)
        self.assertRaises(ValueError, gameplay, self.root, results, "ranked")

    def test_collector_checks_real_grouped_rows_before_replay_verification(self):
        db = self.root / "test.sqlite"
        builds = {"O": {"id": "a"}, "A": {"id": "b"}, "N": {"id": "c"}}
        with closing(sqlite3.connect(db)) as con:
            con.execute("CREATE TABLE rounds (build_id, transport, terminal, protection_status, protocol_version)")
            con.executemany("INSERT INTO rounds VALUES (?, 'wss', 'completed', ?, 3)",
                            [("a", "none"), ("b", "none"), ("c", "files_match")] * 3)
            con.commit()
        with patch.object(loopback, "subprocess") as processes:
            processes.run.return_value.returncode = 0
            processes.run.return_value.stdout = "checked=9 failed=0"
            self.assertRaises(RuntimeError, loopback.verify, db, expected_rounds("channel", builds), {})
            processes.run.assert_not_called()
            rows = loopback.verify(db, expected_rounds("wss", builds), {})
            self.assertEqual(("c", "wss", "completed", "files_match", 3, 3), rows[-1])
            processes.run.assert_called_once()

    def test_foreground_rechecks_captures_even_when_both_copies_match(self):
        results = batch(self.root, "foreground")
        original = self.root / "07-B3-A/profile/Godot/app_userdata/Precision Arena/diagnostics/01.json"
        measured = self.root / "measured/B3-A/01.json"
        saved = json.loads(original.read_text())
        short = capture("B3", index=1)
        short["frames"] = dict(intervalUs=histogram(4000, 4100), processUs=histogram(300, 310, 2))
        short["pumps"]["durationUs"] = histogram(50, 60, 2)
        missing = dict(saved, samples=[], input=dict(saved["input"], stored=0))
        for r, reason in ((short, "Incomplete round capture"), (missing, "press samples")):
            write(original, r)
            write(measured, r)
            self.assertRaisesRegex(ValueError, reason, gameplay, self.root, results, "foreground")
        write(original, saved)
        write(measured, saved)
        path = self.root / "channel-audit.json"
        write(path, dict(json.loads(path.read_text()), hostExit=1))
        self.assertRaisesRegex(ValueError, "host exit", gameplay, self.root, results, "foreground")
