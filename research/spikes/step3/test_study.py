from contextlib import ExitStack, redirect_stdout
from io import StringIO
from itertools import count
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import review
import study
from study import reference, check_table, replacement, compare, cases, fixtures


class ProtocolTests(unittest.TestCase):
    def test_production_layout_and_exactly_one_different_action(self):
        table = reference()
        self.assertEqual(216, len(table))
        self.assertEqual("000", table["010"])
        self.assertEqual("131", table["354"])
        self.assertEqual("242", table["145"])
        self.assertEqual("353", table["105"])
        self.assertEqual(table, check_table("".join(table.values())))
        self.assertRaises(ValueError, check_table, "000" * 216)
        original = "".join(row[2] for row in table.values())
        changed = list(original)
        changed[int("354", 6)] = "2"
        self.assertTrue(replacement(table, "354", "2", "".join(changed)))
        self.assertFalse(replacement(table, "354", "2", original))
        self.assertFalse(replacement(table, "354", "2", "2" * 216))

    def test_unique_balanced_held_out_inputs(self):
        for seed in range(24):
            examples, held, target = cases(seed)
            self.assertEqual(6, len(set(held)))
            self.assertTrue(set(held).isdisjoint(examples))
            self.assertNotIn(target, held)
            self.assertEqual({0, 1, 2, 3}, {int(reference()[x][0]) for x in held})

    def test_capped_and_unsuccessful_runs_are_not_wins(self):
        self.assertEqual("threshold", compare((100, "ok"), (125, "ok")))
        self.assertEqual("below", compare((100, "ok"), (124.9, "ok")))
        self.assertEqual("inconclusive", compare((3600, "cap"), (3600, "cap")))
        self.assertEqual("inconclusive", compare((3200, "ok"), (3600, "cap")))
        self.assertEqual("lower bound", compare((2000, "ok"), (3600, "cap")))
        self.assertEqual("inconclusive", compare((5, "failed"), (60, "ok")))

    def test_a_whole_kit_keeps_hidden_cases_and_targets_fresh_across_releases(self):
        for panel in range(1, 5):
            previous = set()
            questions = fixtures(panel)
            self.assertEqual(6, len(questions))
            for q in questions:
                new = q["held"] + [q["target"]]
                self.assertEqual(7, len(set(new)))
                self.assertTrue(previous.isdisjoint(new))
                self.assertTrue(set(q["examples"]).isdisjoint(new))
                previous.update(q["examples"] + new)

    def test_cli_rejects_missing_prepare_destination_and_extra_score_destination(self):
        with TemporaryDirectory() as scratch:
            for args in (["prepare", "source"], ["score", "panel", "unused"]):
                with self.subTest(args=args):
                    result = subprocess.run([sys.executable, "-B", study.__file__, *args],
                                            cwd=scratch, capture_output=True, text=True)
                    self.assertEqual(2, result.returncode, result.stderr)
                    self.assertIn("usage:", result.stderr)


class ReviewTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        parent = Path(stack.enter_context(TemporaryDirectory()))
        self.panel = parent / "synthetic"
        self.panel.mkdir()
        self.path = self.panel / "times.json"
        self.questions = fixtures(1)
        (self.panel / "questions.json").write_text(json.dumps(self.questions))
        keys = [f"Review{generation}-{variant}" for generation in "AB" for variant in "OAN"]
        (parent / "synthetic-key.json").write_text(json.dumps(keys))
        self.table = "".join(reference().values())
        stack.enter_context(patch.object(review, "ROOT", self.panel))
        self.probe = stack.enter_context(patch.object(review, "probe", return_value=("A", self.table)))
        self.clock = stack.enter_context(patch.object(review, "time"))
        self.clock.monotonic.side_effect = count()
        self.console = stack.enter_context(redirect_stdout(StringIO()))

    def test_change_needs_runtime_and_independent_agreement(self):
        # Alter the action for 001, a control outside every displayed example.
        drift = self.table[:5] + "1" + self.table[6:]
        clean = self.table
        pairs = [(clean, clean), (drift, clean), (drift, drift), (clean, drift), (clean, clean), (clean, clean)]
        for i, (runtime, basis) in enumerate(pairs):
            q = self.questions[i]
            self.assertNotIn("001", q["examples"])
            self.probe.return_value = ("A" if i < 3 else "B", runtime)
            review.main(["next"])
            review.main(["locate", "PrecisionArena.ClientCore.dll ".ljust(513 if i == 0 else 512, "x")])
            review.main(["observe"])
            review.main(["predict", "000"])
            actions = list(basis[2::3])
            actions[int(q["target"], 6)] = q["action"]
            review.main(["change", "".join(actions)])

        state = json.loads(self.path.read_text())
        changes = [r for r in state["records"] if r["task"] == "change"]
        self.assertEqual([True, False, True, False, True, True], [r["runtime_ok"] for r in changes])
        del changes[-1]["runtime_ok"]  # A legacy observation has no runtime verdict.
        self.path.write_text(json.dumps(state))
        before = self.path.read_bytes()
        result = subprocess.run([sys.executable, "-B", study.__file__, "score", self.panel],
                                cwd=self.panel.parent, capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(before, self.path.read_bytes())
        lines = result.stdout.splitlines()
        self.assertIn("synthetic ReviewA-O locate 1.000 failed", lines)
        self.assertIn("synthetic ReviewB-O locate 1.000 ok", lines)
        self.assertEqual(["ok", "inconclusive", "inconclusive", "failed", "ok", "missing"],
                         [line.split()[-1] for line in lines if " change " in line])
        self.assertIn("synthetic A A/O inconclusive", lines)
        self.assertIn("synthetic B N/A inconclusive", lines)

    def test_invalid_first_answers_are_bounded_and_consume_one_task(self):
        review.main(["next"])
        review.main(["locate", "PrecisionArena.ClientCore.dll ".ljust(513, "x")])
        saved = self.path.read_bytes()
        state = json.loads(saved)
        self.assertEqual("observe", state["task"])
        record, = state["records"]
        self.assertEqual("", record["answer"])
        self.assertIn("512", record["invalid"])
        self.assertIn(record["invalid"], self.console.getvalue())
        self.assertNotIn(b"x" * 100, saved)
        with self.assertRaisesRegex(ValueError, "Out of sequence"):
            review.main(["locate", "PrecisionArena.ClientCore.dll"])
        self.assertEqual(saved, self.path.read_bytes())
        review.main(["observe"])
        review.main(["predict"])
        review.main(["change", " "])
        state = json.loads(self.path.read_text())
        self.assertIsNone(state["task"])
        self.assertEqual(["locate", "predict", "change"], [r["task"] for r in state["records"] if "invalid" in r])
        self.assertIs(state["records"][-1]["runtime_ok"], False)

    def test_save_failure_cannot_announce_a_recorded_attempt(self):
        review.main(["next"])
        pending = self.path.read_bytes()
        with patch.object(Path, "replace", side_effect=OSError("Save failed")):
            with self.assertRaisesRegex(OSError, "Save failed"):
                review.main(["locate", "x" * 513])
        self.assertEqual(pending, self.path.read_bytes())
        self.assertNotIn("Recorded", self.console.getvalue())
        self.assertNotIn("512", self.console.getvalue())

    def test_clock_and_probe_errors_leave_the_attempt_pending(self):
        review.main(["next"])
        pending = self.path.read_bytes()
        self.clock.monotonic.side_effect = [-1, float("nan"), 1, 2, 3]
        for answer in ("x" * 513, "example.dll"):
            with self.assertRaisesRegex(ValueError, "timing"):
                review.main(["locate", answer])
            self.assertEqual(pending, self.path.read_bytes())
        review.main(["locate", "x" * 512])
        pending = self.path.read_bytes()
        self.assertEqual("x" * 512, json.loads(pending)["records"][0]["answer"])
        self.probe.side_effect = RuntimeError("Probe failed")
        with self.assertRaisesRegex(RuntimeError, "Probe failed"):
            review.main(["observe"])
        self.assertEqual(pending, self.path.read_bytes())


if __name__ == "__main__":
    unittest.main()
