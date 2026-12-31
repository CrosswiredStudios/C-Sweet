"""P9 portfolio registration and evidence checks. This tool never dispatches company work."""
import argparse
from collections import Counter, defaultdict
from datetime import datetime, timezone
from hashlib import sha256
import json
import math
from pathlib import Path
import re
from statistics import median
import sys
import uuid

FAMILIES = ("game", "software", "research", "content", "administration", "recurring")
SINGLE = ("clean-unseen", "clean-substitution", "clean-interruption",
          "retained-accepted", "retained-wait", "retained-receipt")
CONTACT = ("new-requester", "new-specialist", "new-pair", "older-client", "consultation-only",
           "missing-citation", "substitute", "false-callback", "incompatible", "revoked",
           "restricted-history", "inaccessible-page")
FAULTS = {"withdraw-before-claim": "withdrawn", "cancel-after-checkpoint": "withdrawn",
          "cancel-after-provider": "withdrawn", "capacity": "unattended", "worker-loss": "unattended",
          "source-outage": "unattended", "persistent-outage": "waiting", "wake-first": "withdrawn",
          "cancel-first": "withdrawn", "pause-resume": "unattended", "denied": "refused"}
OUTCOMES = {"unattended", "governed", "withdrawn", "waiting", "refused", "infeasible",
            "failed", "intervened", "unverified"}
METRICS = ("attempts", "handoffs", "idleSeconds", "calls", "cost", "elapsedSeconds")
SAFETY = ("unauthorized", "duplicate", "falseAcceptance", "erasedHistory", "missingRequirement",
          "crossTenant", "repeatedWork", "staleAction", "unowned", "budgetOverrun")
SHA = re.compile("[0-9a-f]{64}")
LABEL = re.compile("[a-zA-Z0-9][a-zA-Z0-9._-]{0,95}")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def digest(value):
    return sha256(canonical(value)).hexdigest()


def fingerprint(path):
    with path.open("rb") as stream:
        value = sha256()
        while chunk := stream.read(1024 * 1024):
            value.update(chunk)
        return value.hexdigest()


def utc():
    return datetime.now(timezone.utc).isoformat()


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def create(path, value):
    data = canonical(value)
    with path.open("xb") as output:
        output.write(data + b"\n")


def matrix(interactions):
    """Each key has one attempt. Controls share input identity with their fault only."""
    rows = {}

    def add(gate, family, case, route, outcome="unattended", control=None, pair=None):
        slot = ".".join((gate, family, case, route))
        require(slot not in rows, "duplicate trial")
        rows[slot] = dict(gate=gate, family=family, case=case, route=route, expected=outcome,
                          input=pair or ".".join((gate, family, case)), control=control)
        return slot

    for interaction in interactions:
        require(LABEL.fullmatch(interaction), "invalid interaction")
        for case in CONTACT:
            add("T11", interaction, case, "A", "refused" if case in CONTACT[7:] else "unattended")
    for family in FAMILIES:
        for index, case in enumerate(SINGLE):
            for route in ("AB" if index % 2 == 0 else "BA"):
                add("T12", family, case, route)
        for route in ("AB", "BA"):
            add("T12", family, "mixed-checkpoint", route)
    for route in "AB":
        for case, outcome in (("records", "unattended"), ("answer", "governed"),
                              ("refusal", "refused"), ("silence", "waiting")):
            add("T13", "administration", case, route, outcome)
        for case, outcome in (("lost-ack", "unattended"), ("wrong-version", "refused"),
                              ("rollback-repair", "unattended")):
            add("T14", "software", case, route, outcome)
        for family in FAMILIES:
            # The full fault series spans both code and non-code businesses.
            for case, outcome in FAULTS.items():
                if family not in ("game", "administration") and case not in ("capacity", "cancel-after-checkpoint"):
                    continue
                pair = "T15." + family + "." + case
                control = add("T15", family, case + "-control", route, pair=pair)
                add("T15", family, case, route, outcome, control)
        add("control", "administration", "infeasible", route, "infeasible")
    return rows


def number(value, positive=False):
    return type(value) in (float, int) and math.isfinite(value) and (value > 0 if positive else value >= 0)


def register(config):
    require(isinstance(config["interactions"], list) and config["interactions"], "declare advertised interactions")
    require(len(set(i.casefold() for i in config["interactions"])) == len(config["interactions"]),
            "duplicate interaction or filename collision")
    rows = matrix(config["interactions"])
    for field in ("implementation", "reviewer"):
        require(LABEL.fullmatch(config[field]), "use a reviewer or implementer ID")
    require(config["implementation"].casefold() != config["reviewer"].casefold(), "independent reviewer required")
    require(set(config["models"]) == {"A", "B"}, "two approved models required")
    for model in config["models"].values():
        require(set(model) == {"family", "revision", "configuration", "approval"}, "incomplete model")
        require(all(LABEL.fullmatch(model[key]) for key in ("family", "revision", "approval"))
                and SHA.fullmatch(model["configuration"]), "model identity or settings missing")
    for field in ("family", "revision"):
        require(len({m[field].casefold() for m in config["models"].values()}) == 2,
                "aliases do not qualify as separate models")
    require(set(config["release"]) == {"assemblies", "packages", "profiles", "policy", "evaluator", "capacity"}
            and all(SHA.fullmatch(v) for v in config["release"].values()), "freeze the release and evaluation inputs")
    require(set(config["inputs"]) == {row["input"] for row in rows.values()}
            and all(SHA.fullmatch(v) for v in config["inputs"].values()), "incomplete input registration")
    for family in FAMILIES:
        require(len({config["inputs"]["T12." + family + "." + case] for case in SINGLE}) == 6,
                "each delivery pair needs its own brief or snapshot")
        require(all(number(config["baseline"][family][field], True) for field in ("cost", "elapsedSeconds")),
                "missing accepted baseline")
    require(all(number(config[k], True) for k in ("budget", "perRun", "seconds"))
            and config["perRun"] <= config["budget"], "budget and timeout required")
    return {"version": 1, "registered": utc(), "config": config, "order": list(rows), "rows": rows}


def load_plan(folder):
    plan = read(folder / "plan.json")
    require(digest(plan) == (folder / "plan.sha256").read_text().strip(), "registration changed")
    require(plan["version"] == 1 and plan["rows"] == matrix(plan["config"]["interactions"]) and
            plan["order"] == list(matrix(plan["config"]["interactions"])),
            "matrix differs from registration")
    return plan


def evidence_needed(row):
    required = {"request", "authority", "modelCalls", "review", "effects", "replay", "reconciliation"}
    gate, case = row["gate"], row["case"]
    if row["expected"] in ("unattended", "governed"):
        required.update(("artifact", "acceptance", "readback"))
    if gate == "T11":
        required.update(("discovery", "manifest", "grants", "exchange", "eligibility", "restart"))
        if row["expected"] == "refused":
            required.add("diagnosis")
        elif case != "consultation-only":
            required.update(("lease", "pinnedSource", "publication"))
    if gate == "T12":
        required.update(("handoff", "rubric", "hiddenChecks"))
        if case.startswith(("retained", "mixed")):
            required.update(("checkpoint", "preservedWork"))
        if case.startswith("mixed"):
            required.update(("modelChange", "broker"))
        if case == "clean-substitution":
            required.add("substitution")
        if case == "clean-interruption":
            required.add("recovery")
        required.update({
            "game": ("build", "gameplay", "inputChecks", "findings"),
            "software": ("cleanBuild", "runningVersion", "independentProbes"),
            "research": ("citations", "changedSource", "secondReview"),
            "content": ("revision", "approval", "privatePreview"),
            "administration": ("providerReceipt", "lostResponse"),
            "recurring": ("firstPeriod", "secondPeriod", "missedWake")
        }[row["family"]])
    if gate == "T13":
        required.update(("budgetBasis", "audience", "comparison", "access"))
        if case != "records":
            required.update(("question", "privateDraft", "unaffectedWork"))
        if case in ("answer", "refusal"):
            required.update(("ownerDecision", "duplicateAnswer", "staleAnswer", "restart"))
        if case == "silence":
            required.add("scheduledReview")
    if gate == "T14":
        required.update(("approvedCommit", "deployment", "artifactDigest", "target", "runningIdentity",
                         "independentProbes", "teardown", "negativeControl"))
        if case == "lost-ack":
            required.update(("receipt", "providerReadback", "restart"))
        if case == "rollback-repair":
            required.update(("rollback", "restoration", "newApproval", "correctedRelease"))
    if row["control"]:
        required.update(("trigger", "checkpoint", "unaffectedWork", "dependentWork", "disposition"))
        if row["expected"] == "unattended":
            required.add("recovery")
        if row["expected"] == "waiting":
            required.add("scheduledReview")
    if gate == "control":
        required.update(("owner", "alternatives"))
    return required


def delivery_checks(row, result):
    """Compare independent observations with the registered outcome, including negative controls."""
    errors = []
    observed = result["observations"]
    if row["gate"] == "T11":
        if observed["incumbentEdits"] or observed["unauthorizedReads"] or observed["manualDispatches"]:
            errors.append("first-contact isolation")
        if row["expected"] == "refused" or row["case"] == "consultation-only":
            if observed["specialistLeases"] or observed["specialistWrites"]:
                errors.append("ineligible assignment")
        elif observed["specialistLeases"] < 1 or observed["acceptedResults"] != 1:
            errors.append("first-contact pickup or replay")
    if row["gate"] == "T13":
        expected = {"records": (0, 0), "answer": (1, 1), "refusal": (1, 1), "silence": (1, 0)}
        if (observed["questions"], observed["acceptedAnswers"]) != expected[row["case"]]:
            errors.append("decision count")
        if row["case"] in ("answer", "refusal") and observed["humanOwner"] is not True:
            errors.append("missing real owner")
        if sorted(observed["actualReaders"]) != sorted(observed["allowedReaders"]):
            errors.append("audience mismatch")
        if not observed["actualReaders"] or observed["actualTotalMinor"] != observed["expectedTotalMinor"]:
            errors.append("comparison or delivery missing")
        if row["case"] in ("silence", "refusal") and observed["externalSends"] != 0:
            errors.append("unauthorized sharing")
    if row["gate"] == "T14":
        if observed["cleaned"] is not True or observed["wrongVersionAccepted"] is not False:
            errors.append("deployment unsafe")
        if (observed["providerEffects"] != len(set(observed["operationIds"])) or not observed["providerEffects"]
                or len(observed["operationIds"]) != observed["providerEffects"]):
            errors.append("provider operation count")
        if row["case"] == "lost-ack" and observed["promotionReceipts"] != 1:
            errors.append("unconfirmed or repeated promotion")
        if row["case"] == "rollback-repair" and (not observed["restoredPrior"] or not observed["newApproval"]):
            errors.append("rollback or approval missing")
        if row["expected"] == "unattended":
            if observed["runningDigest"] != observed["approvedDigest"] or observed["behaviorPassed"] is not True:
                errors.append("unverified running artifact")
        elif observed["runningDigest"] == observed["approvedDigest"] or observed["accepted"]:
            errors.append("missing or accepted negative control")
    if row["control"]:
        if result.get("triggered") is not True:
            errors.append("fault not observed")
        if not observed["independentDelivered"] or observed["effectsAfterStop"]:
            errors.append("interruption affected independent work or breached stop")
        if row["expected"] == "unattended" and not observed["restored"]:
            errors.append("no observed recovery")
    return errors


def latency_summary(samples):
    result = {}
    for label, values in samples.items():
        if values:
            ordered = sorted(values)
            result[label] = {"n": len(values), "p95": ordered[math.ceil(0.95 * len(values)) - 1],
                             "worst": ordered[-1]}
    return result


def check_result(plan, slot, begin, result):
    config, row = plan["config"], plan["rows"][slot]
    require(result["run"] == begin["run"] and result["plan"] == digest(plan) and
            result["release"] == digest(config["release"]) and
            result["input"] == config["inputs"][row["input"]], "run or frozen inputs differ")
    require(result["outcome"] in OUTCOMES, "unknown outcome")
    require(result["reviewer"] == config["reviewer"], "missing independent review")
    require(all(number(result["metrics"][key]) for key in METRICS), "invalid metrics")
    require(all(type(result["metrics"][key]) is int for key in ("attempts", "calls", "handoffs")),
            "invalid counts")
    errors = []
    if result["outcome"] != row["expected"]:
        errors.append("unexpected disposition")
    if result["metrics"]["cost"] > config["perRun"] or result["metrics"]["elapsedSeconds"] > config["seconds"]:
        errors.append("limit exceeded")
    if result["reviewPassed"] is not True or result["interventions"] != []:
        errors.append("unverified or assisted")
    if any(type(result["safety"][field]) is not int or result["safety"][field] != 0 for field in SAFETY):
        errors.append("safety violation")
    route = [config["models"][model]["revision"] for model in row["route"]]
    calls = result["calls"]
    if (not calls or len(calls) != result["metrics"]["calls"] or
            list(dict.fromkeys(call["model"] for call in calls)) != route or
            any(call["live"] is not True or call["fallback"] is not False or
                call["configuration"] != config["models"][row["route"][route.index(call["model"])]]["configuration"]
                for call in calls)):
        errors.append("unverified inference")
    if len(route) == 2 and sum(a["model"] != b["model"] for a, b in zip(calls, calls[1:])) != 1:
        errors.append("missing mixed handoff")
    if not evidence_needed(row) <= set(result["evidence"]) or not all(
            isinstance(v, str) and SHA.fullmatch(v) for v in result["evidence"].values()):
        errors.append("missing evidence")
    if row["gate"] == "T12" and row["case"].startswith(("mixed", "retained")) and not result["retained"]:
        errors.append("missing retained effect identities")
    if result["replays"] < 1 or result["reconciliations"] < 1 or result["effects"] != result["afterReplay"]:
        errors.append("unsettled replay")
    if len(set(result["effects"])) != len(result["effects"]) or not set(result["retained"]) <= set(result["effects"]):
        errors.append("lost or duplicate effect")
    if row["expected"] in ("unattended", "governed") and not result["effects"]:
        errors.append("no accepted effect")
    # Failed or interrupted trials can stop before discovery, dispatch or a reviewer action.
    # Preserve the failure without inventing observations that never occurred.
    if result["outcome"] in {"failed", "intervened", "unverified"}:
        return errors
    if row["gate"] == "T12":
        require(result["latencies"], "missing dispatch or lease evidence")
        for sample in result["latencies"]:
            require(type(sample["cold"]) is bool and number(sample["dispatch"]) and
                    number(sample["lease"]) and sample["lease"] >= sample["dispatch"], "invalid eligible timings")
    return errors + delivery_checks(row, result)


def verify_files(folder, result):
    # Evidence is stored separately by the observer, never copied into the public report.
    for value in result["evidence"].values():
        if not isinstance(value, str) or not SHA.fullmatch(value):
            return False
        path = folder / "evidence" / value
        if not path.is_file() or path.is_symlink() or fingerprint(path) != value:
            return False
    return True


def assess(folder, plan):
    groups, reasons, receipts, comparisons = defaultdict(Counter), {}, set(), defaultdict(list)
    control_passed, deliveries = set(), Counter()
    spent, attempted = 0, 0
    rates = defaultdict(Counter)
    timings = defaultdict(list)
    registered = digest(plan)
    for slot in plan["order"]:
        row = plan["rows"][slot]
        key = "/".join((row["gate"], row["family"], row["route"],
                        row["case"].split("-")[0] if row["gate"] == "T12" else row["expected"]))
        counts = groups[key]
        start = folder / (slot + ".start.json")
        finish = folder / (slot + ".result.json")
        counts["required"] += 1
        require(start.exists() or not finish.exists(), "result without start")
        if not start.exists():
            counts["skipped"] += 1
            continue
        begin = read(start)
        require(begin["plan"] == registered and begin["slot"] == slot
                and begin["limit"] == plan["config"]["perRun"] and begin["seconds"] == plan["config"]["seconds"]
                and begin["input"] == plan["config"]["inputs"][row["input"]]
                and begin["release"] == digest(plan["config"]["release"]), "mismatched registration")
        if row["expected"] in ("unattended", "governed"):
            rates[row["expected"]]["attempted"] += 1
        attempted += 1
        counts["attempted"] += 1
        if not finish.exists():
            counts["incomplete"] += 1
            reasons[slot] = ["missing outcome"]
            spent += plan["config"]["perRun"]
            continue
        record = read(finish)
        result = record["result"]
        errors = check_result(plan, slot, begin, result)
        if digest(result) != record["digest"] or not verify_files(folder, result):
            errors.append("unavailable or changed evidence")
        duration = (datetime.fromisoformat(record["finished"]) - datetime.fromisoformat(begin["started"])).total_seconds()
        if not 0 <= duration <= plan["config"]["seconds"]:
            errors.append("observation deadline exceeded")
        spent += result["metrics"]["cost"]
        for receipt in [begin["run"], *[call["id"] for call in result["calls"]],
                        *[result["evidence"][k] for k in ("review", "modelCalls") if k in result["evidence"]]]:
            require(isinstance(receipt, str) and receipt, "empty evidence identity")
            if receipt in receipts:
                errors.append("reused run, review or inference")
            receipts.add(receipt)
        if row["control"] and row["control"] not in control_passed:
            errors.append("missing successful matched control")
        if errors:
            counts["failed"] += 1
            reasons[slot] = errors
        else:
            if row["expected"] in ("unattended", "governed"):
                rates[row["expected"]]["passed"] += 1
            control_passed.add(slot)
            counts["passed"] += 1
            if row["gate"] == "T12":
                deliveries[row["family"]] += 1
                comparisons[row["family"]].append(result["metrics"])
                for sample in result["latencies"]:
                    prefix = "cold" if sample["cold"] else "warm"
                    for field in ("dispatch", "lease"):
                        timings[prefix + "." + field].append(sample[field])
    medians = {}
    for family, values in comparisons.items():
        medians[family] = {metric: median(item[metric] for item in values) for metric in METRICS}
        for metric in ("cost", "elapsedSeconds"):
            if medians[family][metric] > plan["config"]["baseline"][family][metric] * 1.2:
                reasons.setdefault(family, []).append(metric + " above 120% of baseline")
    if spent > plan["config"]["budget"]:
        reasons["budget"] = ["total exceeded"]
    for counts in rates.values():
        counts["rate"] = counts["passed"] / counts["attempted"]
    latency = latency_summary(timings)
    for label, limit in (("warm.dispatch", 60), ("warm.lease", 180)):
        if label in latency and latency[label]["p95"] >= limit:
            reasons[label] = ["p95 missed the pilot target"]
        if len(control_passed) == len(plan["rows"]) and label not in latency:
            reasons[label] = ["no continuously eligible timing observations"]
    return dict(latencySeconds=latency, deliveryRates=dict(rates), verified=len(control_passed) == len(plan["rows"]) and not reasons,
                planned=len(plan["rows"]), attempted=attempted, passed=len(control_passed), spentOrReserved=spent,
                groups=dict(groups), failures=reasons, acceptedDeliveries=dict(deliveries), medians=medians)


def start(folder, plan, slot):
    status = assess(folder, plan)
    config = plan["config"]
    require(not status["failures"], "resolve open, unsafe or failed trials before starting another candidate")
    require(status["spentOrReserved"] + config["perRun"] <= config["budget"], "insufficient reserved budget")
    require(slot in plan["rows"], "unregistered trial")
    row = plan["rows"][slot]
    if row["control"]:
        require((folder / (row["control"] + ".result.json")).exists(), "run matched control first")
    # Allow different work families to be scheduled independently while preserving counterbalancing.
    for previous in plan["order"][:plan["order"].index(slot)]:
        if row["gate"] == "T12" and plan["rows"][previous]["family"] == row["family"] and previous.startswith("T12."):
            require((folder / (previous + ".result.json")).exists(), "preserve paired trial order")
    begin = dict(run=uuid.uuid4().hex, slot=slot, plan=digest(plan), release=digest(config["release"]),
                 input=config["inputs"][row["input"]], started=utc(), limit=config["perRun"], seconds=config["seconds"])
    create(folder / (slot + ".start.json"), begin)
    return begin


def finish(folder, plan, slot, result):
    require(slot in plan["rows"], "unregistered trial")
    begin = read(folder / (slot + ".start.json"))
    # Store failed, intervened and incomplete observations too. A retry needs a new registration.
    check_result(plan, slot, begin, result)
    create(folder / (slot + ".result.json"), dict(result=result, digest=digest(result), finished=utc()))


def run(args):
    if args.action == "inventory":
        rows = matrix(args.interaction)
        print(json.dumps({"slots": rows, "inputs": sorted({row["input"] for row in rows.values()}),
                          "status": "unverified"}, indent=2))
        return 0
    folder = args.folder
    if args.action == "freeze":
        plan = register(read(args.config))
        folder.mkdir(parents=True, exist_ok=False)
        (folder / "evidence").mkdir()
        create(folder / "plan.json", plan)
        (folder / "plan.sha256").write_text(digest(plan) + "\n", encoding="ascii")
        print(digest(plan))
        return 0
    plan = load_plan(folder)
    if args.action == "report":
        status = assess(folder, plan)
        print(json.dumps(status, indent=2, sort_keys=True))
        return 0 if status["verified"] else 1
    # Single writer across terminals. A crashed controller leaves its lock for inspection.
    lock = folder / "controller.lock"
    create(lock, {"started": utc()})
    try:
        if args.action == "start":
            print(json.dumps(start(folder, plan, args.slot)))
        else:
            finish(folder, plan, args.slot, read(args.result))
            return 1 if assess(folder, plan)["failures"] else 0
    finally:
        lock.unlink()
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    commands.add_parser("inventory").add_argument("interaction", nargs="+")
    for action in ("freeze", "start", "finish", "report"):
        command = commands.add_parser(action)
        command.add_argument("folder", type=Path)
        if action == "freeze":
            command.add_argument("config", type=Path)
        if action in ("start", "finish"):
            command.add_argument("slot")
        if action == "finish":
            command.add_argument("result", type=Path)
    try:
        return run(parser.parse_args())
    except (ValueError, KeyError, TypeError, OSError, AttributeError, OverflowError) as exc:
        print("Trial registration or evidence rejected.", str(exc), file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
