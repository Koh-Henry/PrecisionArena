import os
from pathlib import Path
import sys
import tempfile
import unittest

from cost import schedule, extract_start, summary, validate_reports, validate_display, validate_kit, watch_client
from report import pooled, work, launch_gates


class Costs(unittest.TestCase):
    def test_foreground_workload_is_complete_and_alternates(self):
        batches = schedule("foreground")
        self.assertEqual(18, len(batches))
        self.assertEqual(87, sum(n for _, _, n in batches))
        # The order is fixed in research/step3_protocol.md, including the two Ranked transports.
        expected = [(test, v) for test, order in (("B1", "OAN"), ("B2", "NAO"), ("B3", "ANO"),
                                                 ("B4", "ONA"), ("channel", "AON"), ("wss", "NOA"))
                    for v in order]
        self.assertEqual(expected, [(test, v) for v, test, _ in batches])
        self.assertEqual(expected[-6:], [(test, v) for v, test, _ in schedule("ranked")])
        for variant in "OAN":
            self.assertEqual(29, sum(n for v, _, n in batches if v == variant))
        self.assertEqual(21, len(schedule("startup")))

    def test_claim_mismatch_and_missing_timing_fail(self):
        text = "STUDY START 123 41123 300 400 files_match\nSTUDY WORK init 0 4000\nSTUDY WORK menu 0 2000\nSTUDY WORK teardown 1 250\nSTUDY DONE 0"
        parsed = extract_start(text, "N", 0)
        self.assertEqual([600.0, 25.0], parsed["touchedUs"])
        self.assertRaises(ValueError, extract_start, text, "O", 0)
        self.assertRaises(ValueError, extract_start, text.replace("menu", "other"), "N", 0)
        self.assertRaises(ValueError, extract_start, text.replace("teardown", "other"), "N", 0)
        self.assertRaises(ValueError, extract_start, text + "\nSTUDY WORK teardown 2 12", "N", 0)
        self.assertRaises(ValueError, extract_start, text.replace("DONE 0", "DONE 11"), "N", 1)
        self.assertRaises(ValueError, extract_start, text.replace("files_match", "checking"), "N", 0)
        self.assertRaises(ValueError, validate_reports, [], "B1", False)

    def test_summary_uses_nearest_rank(self):
        self.assertEqual(200, summary(range(1, 203))["p99"])

    def test_pair_launch_costs_in_execution_blocks_and_keep_peak_and_time_limits_separate(self):
        rows = [dict(variant=v, test="B1", menuMs=ms, peak=123, steady=99, sessionPeak=peak)
                for v, ms, peak in [("N", 1100, 50_000_201), ("A", 100, 200), ("O", 99, 201)]]
        compare = launch_gates(rows)["B1"]
        self.assertTrue(compare["N/A"]["menuMs"]["passed"])
        self.assertFalse(compare["N/A"]["sessionPeak"]["passed"])
        self.assertFalse(compare["N/O"]["menuMs"]["passed"])
        self.assertTrue(compare["N/O"]["sessionPeak"]["passed"])
        self.assertRaises(ValueError, launch_gates, rows[1:])
        second = [dict(r, menuMs=1000) for r in reversed(rows)]
        self.assertEqual(1000, launch_gates(rows + second)["B1"]["N/A"]["menuMs"]["maxExtra"])

    def test_do_not_average_round_percentiles_or_round_up_the_exact_max(self):
        fast = dict(count=99, buckets=[[900, 99]], max=899)
        slow = dict(count=1, buckets=[[7400, 1]], max=7345)
        self.assertEqual(900, pooled([fast, slow])["p99"])
        self.assertEqual(7345, pooled([fast, slow, slow])["p99"])
        self.assertRaises(ValueError, pooled, [dict(fast, count=2)])

    def test_pool_checks_each_maximum_against_the_exclusive_bucket_bounds(self):
        for upper, lower in ((10, 0), (1000, 990), (1100, 1000), (100_000, 99_900),
                             (110_000, 100_000), (10_000_000, 9_990_000), (2**63-1, 10_000_000)):
            item = dict(count=1, buckets=[[upper, 1]], max=lower)
            self.assertEqual(lower, pooled([item])["max"])
            self.assertRaises(ValueError, pooled, [dict(item, max=lower-1)])
            if upper == 2**63-1:
                self.assertEqual(upper, pooled([dict(item, max=upper)])["max"])
            else:
                self.assertRaises(ValueError, pooled, [dict(item, max=upper)])
        self.assertRaises(ValueError, pooled, [dict(count=1, buckets=[[8000, 1]], max=4000)])
        self.assertRaises(ValueError, pooled, [dict(count=1, buckets=[[6940, 1]], max=6939)])
        self.assertRaises(ValueError, pooled, [dict(count=2, buckets=[[900, 1], [900, 1]], max=899)])

    def test_work_counts_touched_frames_and_discards_whole_startup_warmup(self):
        rows = [dict(warmup=i == 0, variant="N", workUs=dict(init=[x]), touchedUs=[x]) for i, x in enumerate((501, 430, 419))]
        self.assertEqual(430, work(rows)["N"]["init"]["p99"])
        self.assertEqual(2, work(rows)["N"]["touched"]["n"])

    def test_wrong_build_or_unpinned_endpoint_fails_before_any_game_starts(self):
        config = dict(host="127.0.0.1", port=7443, pin="a" * 64, buildId="test")
        validate_kit(config, "test", "a" * 64)
        for k, v in (("buildId", "other"), ("host", "example.invalid"), ("port", 8888), ("pin", "b"*64)):
            self.assertRaises(ValueError, validate_kit, dict(config, **{k: v}), "test", "a" * 64)

    def test_headless_wrong_display_and_incomplete_render_cannot_pass(self):
        env = dict(windowMode="Fullscreen", maxFps=0, vsync="Enabled", windowSize="2560x1600",
                   refreshHz=239.99, adapter="NVIDIA GeForce RTX 5070 Ti Laptop GPU", renderingDriver="opengl3")
        shots = dict(awaitingPostDraw=0, callbackToPostDrawUs={"count": 1})
        validate_display(env, shots, "B1")
        self.assertRaises(ValueError, validate_display, env, shots, "B2")
        self.assertRaises(ValueError, validate_display, env, dict(shots, awaitingPostDraw=1), "B1")
        self.assertRaises(ValueError, validate_display, dict(env, windowMode="Minimized"), shots, "B1")
        self.assertRaises(ValueError, validate_display, dict(env, refreshHz=60), shots, "B1")

    @unittest.skipUnless(os.name == "nt", "Windows working set counters")
    def test_monitor_only_collects_its_own_child_process_counters(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "memory.csv"
            code, peak = watch_client([sys.executable, "-B", "-c", "import time; time.sleep(1.4)"],
                                      Path(folder), os.environ.copy(), 10, path)
            self.assertEqual(0, code)
            rows = [list(map(int, line.split(","))) for line in path.read_text().splitlines()[1:]]
            self.assertGreater(len(rows), 0)
            self.assertGreater(peak, 0)
            self.assertEqual(peak, max(r[2] for r in rows))
            self.assertTrue(all(0 < current <= largest for _, current, largest in rows))


if __name__ == "__main__":
    unittest.main()
