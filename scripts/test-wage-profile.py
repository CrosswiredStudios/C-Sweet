"""Reject incomplete or ambiguous annual wage layouts before creating any PDFs."""
from copy import deepcopy
from pathlib import Path
import runpy
import unittest

builder = runpy.run_path(str(Path(__file__).with_name("build-wage-draft.py")))


class WageProfileTests(unittest.TestCase):
    def setUp(self):
        self.profile = deepcopy(builder["PROFILE"])
        self.rules = self.profile["WageDraft"]

    def reject(self):
        with self.assertRaises(ValueError):
            builder["layout"](self.profile)

    def test_edition(self):
        self.rules["Year"] -= 1
        self.reject()

    def test_method(self):
        self.rules["Method"] = "other"
        self.reject()

    def test_private_field_cannot_become_an_agent_input(self):
        self.profile["Fields"]["1040"]["35a"] = [2, 36]
        self.reject()

    def test_duplicate_widget(self):
        self.rules["PrivateFields"]["36"] = [2, 36]
        self.reject()

    def test_duplicate_line(self):
        self.rules["Amounts"]["Tax"].append("26")
        self.reject()

    def test_missing_group(self):
        del self.rules["Amounts"]["Applied"]
        self.reject()

    def test_missing_widget(self):
        del self.profile["Fields"]["1040"]["24c"]
        self.reject()

    def test_unknown_status(self):
        self.rules["Status"]["Joint"] = "c1_8[0]"
        self.reject()

    def test_partial_table_band(self):
        self.rules["Table"]["Limit"] -= 1
        self.reject()

    def test_new_lines_are_mapped_from_the_profile(self):
        self.rules["PrivateFields"]["35z"] = self.rules["PrivateFields"].pop("35a")
        self.rules["Amounts"]["Refund"] = ["35z"]
        lines, _ = builder["layout"](self.profile)
        self.assertEqual("f2_36", lines["35z"])
        self.assertNotIn("35a", lines)
        output = builder["generated_layout"](self.rules, b"form", b"table")
        self.assertIn('["35z"]', output)
        self.assertNotIn('["35a"]', output)
        self.assertIn('const string Refund = "35z"', output)


if __name__ == "__main__":
    unittest.main()
