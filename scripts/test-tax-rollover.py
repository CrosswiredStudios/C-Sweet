"""Regression tests for the read-only tax edition inventory and checklist refresh."""
import json
import runpy
import tempfile
import unittest
from pathlib import Path

tool = runpy.run_path(str(Path(__file__).with_name("tax-rollover.py")))
edition, inventory, update = (tool[k] for k in ("edition", "inventory", "update"))


class Rollover(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.forms = self.root / "scripts/return-forms"
        self.rules = self.root / "src/CSweet.Agent.Finance.TaxPrep/Rules"
        self.forms.mkdir(parents=True)
        self.rules.mkdir(parents=True)
        for year in (2025, 2026):
            info = dict(Schema=1, Year=year, Revision=2)
            manifest = dict(info, Tables={"CA": [f"table-{year}", "hash"]}, Fields={"1040": {}})
            if year == 2025:
                manifest.update(Attachments={"B": ["f1040sb", "hash"]}, Payments={})
            else:
                manifest.update(NewCredit={})
            (self.forms / f"{year}.json").write_text(json.dumps(manifest))
            (self.rules / f"{year}.json").write_text(json.dumps(dict(info, Stage="review")))

    def report(self):
        return inventory(*(edition(self.root, self.root, y) for y in (2025, 2026)))

    def test_logical_sources_and_bidirectional_changes(self):
        result = self.report()
        self.assertIn("2025 only (1) · `B`", result)
        self.assertIn("2026 only (1) · `NewCredit`", result)
        self.assertNotIn("table.CA", result)
        self.assertIn("| Official transfer bundle | absent | absent |", result)

    def test_preserves_checklist_and_evidence(self):
        original = "- [x] retained\n" + tool["START"] + "\nold\n" + tool["END"] + "\nnotes\n"
        result = update(original, self.report())
        self.assertEqual("- [x] retained\n" + self.report() + "\nnotes\n", result)
        self.assertEqual(update(result, self.report()), result)
        for malformed in ("", original * 2, tool["END"] + tool["START"]):
            with self.assertRaises(ValueError):
                update(malformed, self.report())

    def test_rejects_candidate_wrong_year_and_duplicate_sources(self):
        path = self.rules / "2026.json"
        data = json.loads(path.read_text())
        for changes in (dict(Year=2025), dict(Stage="candidate")):
            path.write_text(json.dumps({**data, **changes}))
            with self.assertRaises(ValueError):
                self.report()
        path.write_text(json.dumps(data))
        path = self.forms / "2025.json"
        profile = json.loads(path.read_text())
        profile["Sources"] = {"B": ["other", "hash"]}
        path.write_text(json.dumps(profile))
        with self.assertRaises(ValueError):
            self.report()


if __name__ == "__main__":
    unittest.main()
