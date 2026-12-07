"""Regression checks for the replay's commit- and verdict-bound dispatch."""
import json
from pathlib import Path
import runpy
import tempfile
import unittest


assess = runpy.run_path(str(Path(__file__).with_name("run-journey.py")))["assess"]


class GateDispatchTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.source = "a" * 40
        self.target = "b" * 40
        self.write("candidate.json", {"source": self.source, "target": self.target})

    def write(self, name, contents):
        (self.root / name).write_text(json.dumps(contents), encoding="utf8")

    def test_green_receipt_for_another_commit_never_dispatches_review(self):
        self.write("pre-review.json", {"source": "c" * 40, "target": self.target, "passed": True, "exitCode": 0})
        with self.assertRaisesRegex(ValueError, "disagree"):
            assess(None, self.root, self.root / "journey")

    def test_missed_boot_request_goes_back_to_adrian_before_victor(self):
        self.write("pre-review.json", {"source": self.source, "target": self.target, "passed": False, "exitCode": 1})
        self.write("pre-review.log", {"fault": "boot-media", "reached": 1, "status": 0, "diagnostic": "verifier passed"})
        output = self.root / "journey"
        feedback, outcomes = assess(None, self.root, output)
        self.assertIn("boot-media", feedback)
        self.assertIn("verifier passed", feedback)
        self.assertEqual([], outcomes)
        self.assertEqual("pre-review", json.loads((output / "stage.json").read_text())["stage"])
        self.assertFalse((output / "review-input.json").exists())
