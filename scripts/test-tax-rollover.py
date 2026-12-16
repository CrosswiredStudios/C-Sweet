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
                manifest.update(Attachments={"B": ["f1040sb", "hash"]}, Payments={"year": year, "revision": 1})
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

    def test_partial_companion_tracks_each_policy_and_new_method(self):
        for year in (2025, 2026):
            path = self.forms / f"{year}.json"
            data = json.loads(path.read_text())
            data["PersonalAssembly"] = {
                "year": year, "revision": 1,
                "dependents": {"method": "child-v1", "studentMonths": 5 if year == 2025 else 6},
                "federal": [{"kind": "1040"}]
            }
            if year == 2025:
                data["PersonalAssembly"]["dependentCare"] = {"method": "care-v1"}
            else:
                data["WageDraft"] = {"Year": year, "Method": "wage-v2"}
            path.write_text(json.dumps(data))
        result = self.report()
        self.assertIn("child-v1` | `child-v1` | Compare changes", result)
        self.assertIn("care-v1` | absent | Review for 2026", result)
        self.assertIn("1 entry | 1 entry | Verify unchanged inputs", result)
        self.assertIn("absent | `wage-v2` | Check new flow", result)

    def test_member_import_and_qbi_workflows_are_separate_and_bound_to_rules(self):
        path = self.rules.parent / "MemberWorkflows.json"
        row = dict(Year=2025, RulesRevision=2, Projection="ca-ordinary-1065", Qbi="single-business-per-filer")
        path.write_text(json.dumps([dict(row, CashDistributions={"Method": "partner-services-v1"}), dict(row, Year=2026, Qbi=None)]))
        report = self.report()
        self.assertIn("`ca-ordinary-1065` | `ca-ordinary-1065` | Verify unchanged inputs", report)
        self.assertIn("`single-business-per-filer` | absent | Review for 2026", report)
        self.assertIn("`partner-services-v1` | absent | Review for 2026", report)
        for records in ([row, row], [dict(row, RulesRevision=1)]):
            path.write_text(json.dumps(records))
            with self.assertRaises(ValueError):
                self.report()

    def test_wrong_year_in_companion_or_standalone_draft(self):
        path = self.forms / "2026.json"
        data = json.loads(path.read_text())
        for key, bad in [("PersonalAssembly", {"year": 2025, "revision": 1}),
                         ("BusinessAssembly", {"year": 2026, "revision": False}),
                         ("WageDraft", {"Year": 2025})]:
            path.write_text(json.dumps({**data, key: bad}))
            with self.subTest(section=key), self.assertRaises(ValueError):
                self.report()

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
