"""Offline build and rollover checks for the reviewed partnership questionnaires."""
from copy import deepcopy
from pathlib import Path
import tempfile
import unittest

from partnership_review import FORMS, comparison, compile_review, load_review, read, rows, stage


class PartnershipReviewTests(unittest.TestCase):
    def setUp(self):
        self.profile = read(FORMS / "2025.json")
        self.flow, self.compiled = load_review(self.profile)

    def test_reviewed_questions_and_limits(self):
        data = self.compiled
        self.assertEqual((2025, 5, 34, 32), (data["year"], data["revision"],
                                             len(data["scheduleB"]), len(data["form568"])))
        self.assertEqual({"assetsBelow": 1000000, "receiptsBelow": 250000, "reportOwnershipAtPercent": 50}, data["limits"])
        self.assertIn("during 2025", next(x["prompt"] for x in data["scheduleB"] if x["id"] == "6"))
        self.assertEqual(2014, next(x["radio"] for x in rows(self.flow, "form568") if x["id"] == "N"))

    def test_partner_notice_changes_with_the_edition(self):
        self.assertIn("2025 Schedule K-3", self.compiled["partnerNotice"]["notice"][0])
        for changes in ({"extendedLast": "2025-08-15"}, {"extendedLast": "2026-02-30"},
                        {"method": "always"}, {"exception": [5, -1]}, {"widget": "c2_3[0]"},
                        {"scope": ""}, {"notice": ["No schedule"]}, {"notice": []}):
            flow = deepcopy(self.flow)
            flow["partnerNotice"].update(changes)
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                compile_review(flow, self.profile)

    def test_scope_cannot_shrink_silently(self):
        for section in ("scheduleB", "form568"):
            for index, group in enumerate(self.flow[section]):
                for ordinal, item in enumerate(group["questions"]):
                    with self.subTest(section=section, question=item["id"]):
                        invalid = deepcopy(self.flow)
                        invalid[section][index]["questions"].pop(ordinal)
                        with self.assertRaises(ValueError):
                            compile_review(invalid, self.profile)

    def test_bad_operations_and_ambiguous_targets_are_rejected(self):
        for changes in ({"action": "guess"}, {"no": [2, 34]}, {"id": "3b"}, {"prompt": ""},
                        {"prompt": "{unrecognized}"}, {"prompt": "</script>"}, {"no": [True, 3]},
                        {"yes": [2, 11]}, {"id": "scope"}):
            invalid = deepcopy(self.flow)
            next(rows(invalid, "scheduleB")).update(changes)
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                compile_review(invalid, self.profile)
        for changes in ({"radio": 1025}, {"action": "tradeName"}, {"action": "cashDistribution"}):
            invalid = deepcopy(self.flow)
            next(rows(invalid, "form568")).update(changes)
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                compile_review(invalid, self.profile)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "bad.json"
            path.write_text('{"revision":1,"revision":2}', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "duplicate key"):
                read(path)

    def test_attachment_sources_and_reviewed_order(self):
        rows = deepcopy(self.flow["attachmentRows"])
        rows["caOther"].reverse()
        rows["fedOther"].reverse()
        rows["qbi"][0][1] = "Ordinary income in {year}"
        compiled = compile_review({**self.flow, "attachmentRows": rows}, self.profile)
        self.assertEqual(["utilities", "Utilities"], compiled["attachmentRows"]["fedOther"][0])
        self.assertEqual(["14", "Taxes and licenses"], compiled["attachmentRows"]["caOther"][0])
        self.assertEqual("Ordinary income in 2025", compiled["attachmentRows"]["qbi"][0][1])
        for source in (["Wages", "Another label"], ["Unknown", "Third"], ["Ordinary", "W-2 wages"],
                       ["Ordinary", "X" * 49], ["Ordinary", "</script>"], [1, "Untyped"], []):
            rows["qbi"][0] = source
            with self.subTest(source=source), self.assertRaises(ValueError):
                compile_review({**self.flow, "attachmentRows": rows}, self.profile)
        with self.assertRaises(ValueError):
            compile_review({**self.flow, "attachmentRows": {}}, self.profile)

    def test_combined_expense_statement(self):
        for label in ("Rent", "REPAIRS AND MAINTENANCE", "Total other deductions"):
            rows = deepcopy(self.flow["attachmentRows"])
            rows["fedOther"][0][1] = label
            with self.subTest(label=label), self.assertRaisesRegex(ValueError, "expense statement"):
                compile_review({**self.flow, "attachmentRows": rows}, self.profile)

    def test_invalid_edition_never_compiles(self):
        for change in ({"status": "candidate"}, {"year": 2026}, {"revision": 9}, {"schema": 2},
                       {"sources": {}}, {"test": 1}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                compile_review({**self.flow, **change}, self.profile)
        with self.assertRaises(ValueError):
            compile_review({**self.flow, "limits": {**self.flow["limits"], "reportOwnershipAtPercent": 101}},
                           self.profile)
        for value in (-1, True, 0, 10.5, "123", None):
            with self.subTest(limit=value), self.assertRaises(ValueError):
                compile_review({**self.flow, "limits": {**self.flow["limits"], "assetsBelow": value}}, self.profile)

    def test_staging_does_not_release_or_overwrite_an_edition(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "next.json"
            stage(self.flow, 2026, path)
            candidate = read(path)
            self.assertEqual("candidate", candidate["status"])
            self.assertEqual("REVIEW", candidate["partnerNotice"]["extendedLast"])
            self.assertEqual({"REVIEW"}, set(candidate["sources"].values()))
            self.assertIn('+"year":2026', comparison(self.flow, candidate).replace(" ", ""))
            with self.assertRaises(FileExistsError):
                stage(self.flow, 2026, path)
            with self.assertRaises(ValueError):
                stage(self.flow, 2025, path)
            with self.assertRaises(ValueError):
                compile_review(candidate, {**self.profile, "Year": 2026})
            self.assertEqual(self.compiled, compile_review(self.flow, self.profile))

    def test_a_synthetic_review_can_change_order_limits_and_question_count(self):
        candidate = deepcopy(self.flow)
        profile = deepcopy(self.profile)
        profile["Year"] = candidate["year"] = 2099
        candidate["partnerNotice"]["extendedLast"] = "2100-08-15"
        candidate["limits"]["assetsBelow"] = 1234567
        candidate["scheduleB"].reverse()
        candidate["form568"][0]["questions"].append(dict(id="I4", action="reviewOnly", prompt="New {year} test?"))
        profile["PartnershipReview"]["form568"] += " I4"
        built = compile_review(candidate, profile)
        self.assertEqual("33", built["scheduleB"][0]["id"])
        self.assertIn("2099 Schedule K-3", built["partnerNotice"]["notice"][0])
        self.assertEqual("New 2099 test?", built["form568"][3]["prompt"])
        self.assertEqual(1234567, built["limits"]["assetsBelow"])
        self.assertEqual(1000000, self.compiled["limits"]["assetsBelow"])


if __name__ == "__main__":
    unittest.main()
