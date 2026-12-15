"""Regression checks for the reviewed print order, page scope and widget keys."""
import json
from pathlib import Path
import unittest

from print_assembly import PrintAssembly, validate


class AnnualPrintOrder(unittest.TestCase):
    def setUp(self):
        self.profile = json.loads(Path(__file__).with_name("return-forms").joinpath("2025.json").read_text("utf-8"))
        self.rules = self.profile["PersonalAssembly"]

    def test_reviewed_edition(self):
        rules = validate(self.profile)
        self.assertEqual(rules["year"], 2025)
        self.assertEqual(rules["federalCopyExceptions"], ["A", "B"])
        self.assertEqual(rules["stateOnlyItemization"], "A")
        self.assertEqual({row["kind"]: row["keep"] for row in rules["federal"]+rules["state"] if "keep" in row},
                         {"CA3801": [3, 4], "EIC": [2]})

    def test_different_year(self):
        self.rules["year"] += 1
        with self.assertRaisesRegex(ValueError, "edition"):
            validate(self.profile)

    def test_bad_sort_including_alphanumeric_sequence(self):
        us = self.rules["federal"]
        us[1], us[2] = us[2], us[1]
        with self.assertRaisesRegex(ValueError, "order"):
            validate(self.profile)

    def test_missing_form(self):
        with self.assertRaisesRegex(ValueError, "Missing print templates"):
            PrintAssembly(self.profile).finish()

    def test_no_loss_of_main_return_sides(self):
        self.rules["state"][0]["keep"] = [6]
        with self.assertRaisesRegex(ValueError, "Every main return"):
            validate(self.profile)

    def test_no_double_counting(self):
        self.rules["federal"].append(self.rules["federal"][-1])
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            validate(self.profile)

    def test_copy_exception_cannot_reference_state_form(self):
        self.rules["federalCopyExceptions"].append("CAAdj")
        with self.assertRaisesRegex(ValueError, "attachment rule"):
            validate(self.profile)

    def test_unknown_line(self):
        self.rules["lineLabels"]["S1A"]["missing"] = "14"
        with self.assertRaisesRegex(ValueError, "line labels"):
            validate(self.profile)


if __name__ == "__main__":
    unittest.main()
