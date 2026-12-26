import unittest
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


if __name__ == "__main__":
    unittest.main()
