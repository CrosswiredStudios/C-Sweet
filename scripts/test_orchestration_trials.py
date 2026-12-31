"""Synthetic controller tests. No inference or company delivery is counted here."""
import tempfile
from pathlib import Path
import unittest
from unittest.mock import patch

import orchestration_trials as trials


def candidate():
    pairs = {r["input"] for r in trials.matrix(["consult"]).values()}
    return dict(implementation="builder", reviewer="observer", interactions=["consult"],
                inputs={k: trials.digest(k) for k in pairs},
                models={k: dict(family=k, revision="model-" + k, configuration=trials.digest(k),
                                approval="approved") for k in "AB"},
                release={k: trials.digest(k) for k in
                         ("assemblies", "packages", "profiles", "policy", "evaluator", "capacity")},
                baseline={family: dict(cost=1, elapsedSeconds=60) for family in trials.FAMILIES},
                budget=500, perRun=2, seconds=120)


class TrialTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        (self.folder / "evidence").mkdir()
        self.plan = trials.register(candidate())
        self.slot = "T12.game.clean-unseen.A"

    def result(self, slot=None):
        slot = slot or self.slot
        begin = trials.start(self.folder, self.plan, slot)
        row = self.plan["rows"][slot]
        refs = {}
        for key in trials.evidence_needed(row):
            value = (begin["run"] + key).encode()
            ref = trials.sha256(value).hexdigest()
            (self.folder / "evidence" / ref).write_bytes(value)
            refs[key] = ref
        return dict(**{k: begin[k] for k in ("run", "plan", "input", "release")},
                    outcome=row["expected"], reviewer="observer", reviewPassed=True, interventions=[],
                    safety={k: 0 for k in trials.SAFETY},
                    metrics=dict(attempts=1, handoffs=1, calls=len(row["route"]), elapsedSeconds=60, idleSeconds=10, cost=1),
                    calls=[dict(model="model-" + k, id=begin["run"] + k, live=True,
                                configuration=trials.digest(k), fallback=False) for k in row["route"]],
                    evidence=refs, retained=["old"], effects=["old", "new"], afterReplay=["old", "new"],
                    replays=1, reconciliations=1, triggered=True,
                    latencies=[dict(cold=False, dispatch=12, lease=16)],
                    observations=dict(independentDelivered=True, restored=True, effectsAfterStop=0))

    def finish(self, result, slot=None):
        trials.finish(self.folder, self.plan, slot or self.slot, result)
        return trials.assess(self.folder, self.plan)

    def test_every_family_has_six_matched_inputs_and_both_mixed_directions(self):
        rows = self.plan["rows"]
        for family in trials.FAMILIES:
            deliveries = [r for r in rows.values() if r["gate"] == "T12" and r["family"] == family]
            self.assertEqual(trials.Counter(r["route"] for r in deliveries), dict(A=6, B=6, AB=1, BA=1))
            self.assertEqual(len({r["input"] for r in deliveries}), 7)
        for row in rows.values():
            if row["control"]:
                self.assertEqual(row["input"], rows[row["control"]]["input"])
                self.assertEqual(row["route"], rows[row["control"]]["route"])

    def test_reject_aliases_and_same_reviewer(self):
        for field in ("revision", "family"):
            config = candidate()
            config["models"]["B"][field] = config["models"]["A"][field]
            with self.assertRaises(ValueError):
                trials.register(config)
        with self.assertRaises(ValueError):
            trials.register(dict(candidate(), reviewer="builder"))

    def test_one_verified_delivery_does_not_pass_the_portfolio(self):
        result = self.result()
        report = self.finish(result)
        self.assertEqual({"game": 1}, report["acceptedDeliveries"])
        self.assertFalse(report["verified"])
        self.assertEqual(report["passed"], 1)
        with self.assertRaises(FileExistsError):
            self.finish(result)
        (self.folder / "evidence" / result["evidence"]["artifact"]).write_bytes(b"changed")
        self.assertEqual(trials.assess(self.folder, self.plan)["passed"], 0)

    def test_intervention_remains_in_denominator_and_prevents_retry(self):
        report = self.finish(dict(self.result(), interventions=["manual retry"], outcome="intervened"))
        self.assertEqual(report["deliveryRates"]["unattended"]["rate"], 0)
        with self.assertRaises(ValueError):
            self.result()

    def test_wrong_revision_and_reused_evidence(self):
        result = self.result()
        self.finish(result)
        slot = self.slot[:-1] + "B"
        second = self.result(slot)
        second["evidence"]["review"] = result["evidence"]["review"]
        second["calls"][0]["model"] = "model-A"
        self.assertEqual(len(self.finish(second, slot)["failures"][slot]), 2)

    def test_partial_start_holds_budget_and_blocks_another_trial(self):
        self.result()
        status = trials.assess(self.folder, self.plan)
        self.assertEqual(status["spentOrReserved"], 2)
        self.assertEqual(status["attempted"], 1)
        self.assertFalse(status["verified"])
        with self.assertRaises(ValueError):
            self.result("T13.administration.records.A")

    def test_lost_work_replayed_effects_budget_and_fallback_are_failures(self):
        result = self.result()
        result["metrics"]["cost"] = 3
        result["safety"]["unauthorized"] = 1
        result["afterReplay"] = ["old", "new", "new"]
        result["effects"] = ["new"]
        result["calls"][0]["fallback"] = True
        self.assertEqual(len(self.finish(result)["failures"][self.slot]), 5)

    def test_missing_trigger_and_control_block_the_fault(self):
        fault = "T15.game.capacity.A"
        with self.assertRaises(ValueError):
            self.result(fault)
        control = self.plan["rows"][fault]["control"]
        self.finish(self.result(control), control)
        report = self.finish(dict(self.result(fault), triggered=False), fault)
        self.assertIn("fault not observed", report["failures"][fault])
        self.assertEqual(report["acceptedDeliveries"], {})

    def test_late_review_or_regression_holds_expansion(self):
        result = self.result()
        result["metrics"]["elapsedSeconds"] = 76
        with patch.object(trials, "utc", return_value="2099-01-01T00:00:00+00:00"):
            self.assertIn("observation deadline exceeded", self.finish(result)["failures"][self.slot])

    def test_changed_inputs_and_self_certification_are_rejected(self):
        result = self.result()
        for edit in (dict(input="bad"), dict(reviewer="builder"), dict(release="bad")):
            with self.assertRaises(ValueError):
                self.finish(dict(result, **edit))

    def test_prevents_false_authority_and_unauthorized_sharing(self):
        row = self.plan["rows"]["T13.administration.refusal.A"]
        actual = dict(questions=1, acceptedAnswers=1, humanOwner=False, actualReaders=["partner"],
                      allowedReaders=["internal"], externalSends=1, actualTotalMinor=5, expectedTotalMinor=6)
        errors = trials.delivery_checks(row, dict(observations=actual))
        self.assertEqual(len(errors), 4)
        actual.update(humanOwner=True, actualReaders=["internal"], actualTotalMinor=6, externalSends=0)
        self.assertEqual(trials.delivery_checks(row, dict(observations=actual)), [])

    def test_healthy_wrong_version_cannot_be_accepted(self):
        row = self.plan["rows"]["T14.software.wrong-version.B"]
        actual = dict(cleaned=True, wrongVersionAccepted=False, providerEffects=1,
                      operationIds=["one"], approvedDigest="expected", runningDigest="older", accepted=True)
        self.assertIn("missing or accepted negative control", trials.delivery_checks(row, dict(observations=actual)))
        actual.update(accepted=False)
        self.assertEqual(trials.delivery_checks(row, dict(observations=actual)), [])

    def test_consultation_does_not_confer_execution(self):
        row = self.plan["rows"]["T11.consult.consultation-only.A"]
        actual = dict(incumbentEdits=0, unauthorizedReads=0, manualDispatches=0,
                      specialistLeases=1, specialistWrites=0)
        self.assertEqual(trials.delivery_checks(row, dict(observations=actual)), ["ineligible assignment"])

    def test_latency_threshold_and_median_regression_hold_expansion(self):
        result = self.result()
        result["metrics"]["cost"] = 1.21
        result["latencies"] = [dict(cold=False, dispatch=60, lease=180), dict(cold=True, dispatch=90, lease=190)]
        report = self.finish(result)
        self.assertEqual(set(report["failures"]), {"warm.dispatch", "warm.lease", "game"})
        self.assertEqual(report["latencySeconds"]["cold.lease"]["worst"], 190)
        self.assertEqual(trials.latency_summary(dict(x=list(range(1, 21))))["x"]["p95"], 19)

    def test_matched_order_and_budget_are_checked_before_dispatch(self):
        with self.assertRaises(ValueError):
            self.result("T12.game.clean-unseen.B")
        self.plan["config"]["budget"] = 2
        self.finish(self.result())
        with self.assertRaises(ValueError):
            self.result("T12.game.clean-unseen.B")

    def test_mixed_handoff_requires_calls_on_both_models_in_order(self):
        slot = "T12.game.mixed-checkpoint.AB"
        begin = self.result()
        approval = trials.read(self.folder / (self.slot + ".start.json"))
        begin.update(input=self.plan["config"]["inputs"][self.plan["rows"][slot]["input"]])
        reasons = trials.check_result(self.plan, slot, approval, begin)
        self.assertIn("missing mixed handoff", reasons)

    def test_freeze_preserves_order_and_rejects_changed_plan(self):
        trials.create(self.folder / "plan.json", self.plan)
        (self.folder / "plan.sha256").write_text(trials.digest(self.plan))
        self.assertEqual(trials.load_plan(self.folder)["order"], self.plan["order"])
        (self.folder / "plan.sha256").write_text("tampered")
        with self.assertRaises(ValueError):
            trials.load_plan(self.folder)

    def test_failure_before_dispatch_is_preserved_without_a_fictional_lease(self):
        result = self.result()
        del result["latencies"]
        result.update(outcome="failed", evidence={}, calls=[], effects=[], afterReplay=[], retained=[])
        result["metrics"]["calls"] = 0
        status = self.finish(result)
        self.assertFalse(status["verified"])
        self.assertEqual(status["deliveryRates"]["unattended"]["rate"], 0)
        self.assertIn("unexpected disposition", status["failures"][self.slot])
        self.assertIn("missing evidence", status["failures"][self.slot])

    def test_changed_time_limit_or_approval_is_rejected(self):
        self.result()
        path = self.folder / (self.slot + ".start.json")
        path.write_bytes(trials.canonical(dict(trials.read(path), seconds=3000)))
        with self.assertRaisesRegex(ValueError, "registration"):
            trials.assess(self.folder, self.plan)

    def test_case_aliases_cannot_self_review_or_replace_an_advertised_offer(self):
        with self.assertRaisesRegex(ValueError, "reviewer"):
            trials.register(dict(candidate(), reviewer="BUILDER"))
        with self.assertRaisesRegex(ValueError, "duplicate"):
            trials.register(dict(candidate(), interactions=["consult", "CONSULT"]))

    def test_delivery_cannot_pass_with_missing_inputs(self):
        for key in ("review", "gameplay", "modelCalls", "reconciliation"):
            config = self.plan["rows"][self.slot]
            self.assertIn(key, trials.evidence_needed(config))
        result = self.result()
        del result["evidence"]["gameplay"]
        self.assertIn("missing evidence", self.finish(result)["failures"][self.slot])


if __name__ == "__main__":
    unittest.main()
