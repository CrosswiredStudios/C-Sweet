"""Regression checks for the replay's commit- and verdict-bound dispatch."""
import json
from pathlib import Path
import runpy
import tempfile
import unittest


journey = runpy.run_path(str(Path(__file__).with_name("run-journey.py")))
assess = journey["assess"]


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

    def test_failed_clean_build_returns_the_real_diagnostic_before_browser_checks(self):
        self.write("pre-review.json", {"source": self.source, "target": self.target, "passed": False, "exitCode": 2,
                                      "failedCheck": "build", "diagnostic": "src/main.ts(4,7): Type is not assignable"})
        (self.root / "pre-review.log").write_text("REPLAY_CHECK_BUILD\n", encoding="utf8")
        feedback, outcomes = assess(None, self.root, self.root / "journey")
        self.assertIn("src/main.ts(4,7)", feedback)
        self.assertEqual([], outcomes)

    def test_review_receives_the_observed_media_url_and_exact_source(self):
        faults = ("clean-wrapper", "lost-events", "unstable-seed", "ignored-reset", "late-media", "boot-media")
        rows = []
        for fault in faults:
            clean = fault == "clean-wrapper"
            row = {"fault": fault, "passed": True, "reached": 0 if clean else 1, "status": 0 if clean else 1}
            if fault.endswith("-media"):
                row.update(expectedUrl="/sfx/probe.wav", diagnostic="Prohibited request /sfx/probe.wav")
            rows.append(json.dumps(row))
        (self.root / "pre-review.log").write_text("\n".join(rows), encoding="utf8")
        validation = journey["gate_validation"](self.root, {"source": self.source})
        self.assertIn(self.source, validation["command"])
        self.assertIn("Prohibited request /sfx/probe.wav", validation["diagnosticExcerpt"])
        self.assertTrue(validation["succeeded"])
