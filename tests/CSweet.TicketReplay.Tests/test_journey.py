"""Regression checks for the replay's commit- and verdict-bound dispatch."""
import hashlib
import json
from pathlib import Path
import runpy
import tempfile
import unittest
from types import SimpleNamespace


journey = runpy.run_path(str(Path(__file__).with_name("run-journey.py")))
assess = journey["assess"]


class GateDispatchTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.args = SimpleNamespace(published_scenario=None)
        self.source = "a" * 40
        self.target = "b" * 40
        self.write("candidate.json", {"source": self.source, "target": self.target})

    def write(self, name, contents):
        (self.root / name).write_text(json.dumps(contents), encoding="utf8")

    def test_green_receipt_for_another_commit_never_dispatches_review(self):
        self.write("pre-review.json", {"source": "c" * 40, "target": self.target, "passed": True, "exitCode": 0})
        with self.assertRaisesRegex(ValueError, "disagree"):
            assess(self.args, self.root, self.root / "journey")

    def test_missed_boot_request_goes_back_to_adrian_before_victor(self):
        self.write("pre-review.json", {"source": self.source, "target": self.target, "passed": False, "exitCode": 1})
        self.write("pre-review.log", {"fault": "boot-media", "reached": 1, "status": 0, "diagnostic": "verifier passed"})
        output = self.root / "journey"
        feedback, outcomes = assess(self.args, self.root, output)
        self.assertIn("boot-media", feedback)
        self.assertIn("verifier passed", feedback)
        self.assertEqual([], outcomes)
        self.assertEqual("pre-review", json.loads((output / "stage.json").read_text())["stage"])
        self.assertFalse((output / "review-input.json").exists())

    def test_failed_clean_build_returns_the_real_diagnostic_before_browser_checks(self):
        self.write("pre-review.json", {"source": self.source, "target": self.target, "passed": False, "exitCode": 2,
                                      "failedCheck": "build", "diagnostic": "src/main.ts(4,7): Type is not assignable"})
        (self.root / "pre-review.log").write_text("REPLAY_CHECK_BUILD\n", encoding="utf8")
        feedback, outcomes = assess(self.args, self.root, self.root / "journey")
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

    def test_named_scenario_rejects_a_swallowed_failure_or_another_archive(self):
        archive = b"published checkpoint"
        (self.root / "candidate.zip").write_bytes(archive)
        digest = hashlib.sha256(archive).hexdigest()
        self.args.published_scenario = "wall-reflection"
        for status, checkpoint in ((0, digest), (23, "c" * 64)):
            with self.subTest(status=status, checkpoint=checkpoint):
                detail = (f"Runtime verifier challenge on checkpoint {checkpoint}.\n"
                          "wall-reflection | observed hits=1 | runner=scripts/verify-wall-reflection.mjs"
                          f" | clean exit=0 | injected exit=23 | dispatcher exit={status}")
                self.write("candidate.json", {"validations": [{"command": "node .csweet/pre-review-scenario.mjs",
                           "exitCode": 0, "succeeded": True, "diagnosticExcerpt": detail}]})
                with self.assertRaisesRegex(ValueError, "checkpoint and scenario"):
                    assess(self.args, self.root, self.root / str(status))

    def test_developer_blocked_during_rework_is_the_final_stage(self):
        previous = {"stage": "technical-review", "source": self.source, "submissions": 1}
        self.assertIsNone(journey["blocked_repair"](self.root, previous))
        self.write("result.json", {"result": {"succeeded": True, "value": {
            "disposition": "Blocked", "outcomeCode": "blocked", "summary": "Re-read the file."}}})
        stop = journey["blocked_repair"](self.root, previous)
        self.assertEqual(("development-repair", self.source, "Re-read the file.", 1),
                         (stop["stage"], stop["lastReviewedSource"], stop["summary"], stop["submissions"]))
        self.assertFalse(stop["passed"])
