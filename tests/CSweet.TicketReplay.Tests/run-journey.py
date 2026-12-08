"""Carry a gated Prism Break publication through technical review, Git integration and independent QA."""
import argparse
import hashlib
import json
import os
import re
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid
import xml.etree.ElementTree as ET


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, value):
    path.write_text(json.dumps(value, indent=2), encoding="utf8")


def checkpoint_review_patch(author, candidate):
    # Match InternalGitRepositoryStore.ReviewPatchAsync, including unchanged lines in changed tests.
    with tempfile.TemporaryDirectory() as repo:
        def git(*args):
            return subprocess.check_output(["git", "-c", "core.hooksPath=/dev/null", *args], cwd=repo)
        git("init", "--bare", "-q")
        git("fetch", "-q", str(author / "candidate.bundle"), "HEAD")
        source, target = candidate["source"], candidate["target"]
        if git("rev-parse", "FETCH_HEAD").decode().strip() != source or git("rev-parse", "FETCH_HEAD^").decode().strip() != target:
            raise ValueError("Publication history does not match the named scenario checkpoint")
        tests = [p for p in candidate["files"] if re.search(
            r"(?:^|/)(?:tests?|__tests__|specs?)/|(?:^|[/._-])(?:test|spec)[._-]|[._-]scenarios?\.|(?:Tests?|Specs?)\.[^/]+$", p, re.I)]
        diff = ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames"]
        other = git(*diff, target, source, "--", *[":(exclude,literal)" + p for p in tests])
        test_patch = git(*diff, "--unified=10000000", target, source, "--", *[":(literal)" + p for p in tests]) if tests else b""
        return f"Review base: {target}\n" + (other + test_patch).decode()


def gate_validation(author, gate):
    checks = []
    expected = {"clean-wrapper", "unstable-seed", "lost-events", "ignored-reset", "late-media", "boot-media"}
    seen = set()
    for line in (author / "pre-review.log").read_text(encoding="utf8", errors="replace").splitlines():
        if not line.startswith('{"fault":'):
            continue
        row = json.loads(line)
        fault = row["fault"]
        if fault not in expected or fault in seen:
            raise ValueError("Unexpected or duplicate gate observation: " + fault)
        seen.add(fault)
        observed = row["status"] == 0 if fault == "clean-wrapper" else row["status"] == 1 and row["reached"] > 0
        if row["passed"] is not True or not observed:
            raise ValueError("Green gate receipt contains an unsuccessful check")
        summary = f"{row['fault']}: independent browser observed {row['reached']} fault hits, submitted verifier exit {row['status']}"
        if url := row.get("expectedUrl"):
            diagnostic = next((s.strip() for s in row["diagnostic"].splitlines() if url in s), "")
            summary += f"; expected URL {url}, verifier reported: {diagnostic[:300]}"
        checks.append(summary)
    if seen != expected:
        raise ValueError("The #16 gate requires all six observations")
    return {"command": "independent Chromium pre-review of " + gate["source"], "succeeded": True, "exitCode": 0,
            "diagnosticExcerpt": "\n".join(checks)}


def review(args, output, candidate, publication, prior):
    source, target = candidate["source"], candidate["target"]
    if publication["outcomeCode"] != "code-published" or not any(
            e["kind"] == "commit" and e["value"] == source for e in publication["evidence"]):
        raise ValueError("Adrian did not publish the candidate referenced by the gate")
    fixture = output / "review-input.json"
    write(fixture, {**candidate, "outcome": publication, "priorOutcomes": prior})
    env = {**os.environ, "CSWEET_REVIEW_MODEL_URL": args.url, "CSWEET_REVIEW_MODEL": args.model,
           "CSWEET_REVIEW_FIXTURE": str(fixture), "CSWEET_REVIEW_EXPECTED_OUTCOME": "",
           "CSWEET_REVIEW_USAGE_LOG": str(output / "review-usage.jsonl")}
    subprocess.run(["dotnet", "vstest", str(args.assembly_dir.resolve() / "CSweet.TicketReplay.Tests.dll"),
                    "--Tests:Victor_reviews_the_gated_publication", "--Logger:trx;LogFileName=review.trx",
                    "--ResultsDirectory:" + str(output)], env=env, check=True)
    results = ET.parse(output / "review.trx").findall(".//{*}UnitTestResult")
    if len(results) != 1 or results[0].get("outcome") != "Passed":
        raise ValueError("The independent technical review did not execute successfully")
    result = read(output / "review.json")
    evidence = result["output"]
    if (evidence["sourceCommitSha"], evidence["targetCommitSha"]) != (source, target):
        raise ValueError("Review refers to another change")
    if result["outcomeCode"] not in ("approved", "rejected") or evidence["approved"] != (result["outcomeCode"] == "approved"):
        raise ValueError("Inconsistent technical verdict")
    return result


def integrate(author, output, candidate, verdict):
    output.mkdir()
    source, target = candidate["source"], candidate["target"]
    with tempfile.TemporaryDirectory() as repository:
        def git(*args):
            return subprocess.check_output(["git", "-c", "user.name=Replay", "-c", "user.email=replay@example.invalid",
                                            "-c", "core.hooksPath=/dev/null", *args], cwd=repository).decode().strip()
        git("init", "--bare", "-q")
        git("fetch", "-q", str(author / "candidate.bundle"), "HEAD")
        if git("rev-parse", "FETCH_HEAD") != source or git("rev-parse", source + "^") != target:
            raise ValueError("Candidate history does not match the reviewed pair")
        tree = git("rev-parse", source + "^{tree}")
        # The candidate is a direct child of the target, so its tree is the exact clean merge result.
        integrated = git("commit-tree", tree, "-p", target, "-p", source, "-m", "Integrate reviewed candidate")
        if git("show", "-s", "--format=%P", integrated) != f"{target} {source}" or git("rev-parse", integrated + "^{tree}") != tree:
            raise ValueError("Unexpected integration history or tree")
        archive = output / "source.zip"
        git("archive", "--format=zip", "--output=" + str(archive), integrated)
        write(output / "integration.json", {"integrated": integrated, "source": source, "target": target,
              "itemId": candidate["itemId"], "repositoryId": candidate["repositoryId"],
              "archiveSha256": hashlib.sha256(archive.read_bytes()).hexdigest(), "review": verdict})
        return integrated


def assess(args, author, output, prior=()):
    output.mkdir()
    candidate = read(author / "candidate.json")
    if args.published_scenario:
        digest = hashlib.sha256((author / "candidate.zip").read_bytes()).hexdigest()
        receipts = [v for v in candidate["validations"] if v["command"] == "node .csweet/pre-review-scenario.mjs"]
        if len(receipts) != 1 or not receipts[0]["succeeded"] or receipts[0]["exitCode"] != 0:
            raise ValueError("Publication lacks a passing scenario dispatch receipt")
        detail = receipts[0]["diagnosticExcerpt"]
        lines = detail.splitlines()
        row = re.escape(args.published_scenario) + r" \| observed hits=1 \| runner=.+ \| clean exit=0 \| injected exit=23 \| dispatcher exit=[1-9]\d*"
        if f"Runtime verifier challenge on checkpoint {digest}." not in lines or not any(re.fullmatch(row, line) for line in lines):
            raise ValueError("Dispatch receipt does not identify this checkpoint and scenario")
        candidate["patch"] = checkpoint_review_patch(author, candidate)
        return review_and_integrate(args, author, output, prior, candidate)
    gate = read(author / "pre-review.json")
    if (gate["source"], gate["target"]) != (candidate["source"], candidate["target"]):
        raise ValueError("Pre-review and publication disagree")
    if gate["exitCode"] != 0 or gate["passed"] is not True:
        write(output / "stage.json", {"stage": "pre-review", "source": gate["source"], "passed": False})
        failures = []
        for line in (author / "pre-review.log").read_text(encoding="utf8", errors="replace").splitlines():
            if line.startswith('{"fault":'):
                result = json.loads(line)
                ok = result["status"] == 0 if result["fault"] == "clean-wrapper" else result["reached"] and result["status"] == 1
                if not result.get("passed", ok):
                    failures.append(result)
        if failures:
            return "Repair the independent browser observations on this publication. " + json.dumps(failures), []
        if gate.get("failedCheck") in ("build", "test"):
            return "The clean " + gate["failedCheck"] + " failed on the published Git object.\n" + gate["diagnostic"], []
        log = (author / "pre-review.log").read_text(encoding="utf8", errors="replace")
        raise RuntimeError("Gate could not finish the independent probes. Inspect pre-review.log.\n" + log[-1400:])
    # Supply the externally observed receipt to Victor alongside Adrian's original validations.
    # Keep the publication outcome and the saved candidate fixture intact.
    candidate["validations"] = [*candidate["validations"], gate_validation(author, gate)]
    return review_and_integrate(args, author, output, prior, candidate)


def review_and_integrate(args, author, output, prior, candidate):
    publication = read(author / "result.json")["result"]["value"]
    candidate.setdefault("itemId", str(uuid.uuid4()))  # Older replay captures omit the test-owned work item ID.
    candidate["repositoryId"] = publication["output"]["RepositoryId"]
    verdict = review(args, output, candidate, publication, prior)
    if verdict["outcomeCode"] != "approved":
        write(output / "stage.json", {"stage": "technical-review", "source": candidate["source"], "passed": False})
        return verdict["summary"] + "\n" + "\n".join(verdict["diagnostics"]), [verdict]
    integrated = integrate(author, output / "integration", candidate, verdict)
    subprocess.run([sys.executable, str(Path(__file__).with_name("run-replay.py")), "--input", str(args.input),
                    "--cache", str(args.cache), "--output", str(output / "quality"), "--qa", str(output / "integration"),
                    "--assembly-dir", str(args.assembly_dir), "--url", args.url, "--model", args.model,
                    "--minutes", "120", "--image", args.qa_image], check=True)
    result = read(output / "quality/qa.json")
    qa = result["value"]
    if result["succeeded"] is not True or not any(
            e["kind"] == "commit" and e["value"] == integrated for e in qa["evidence"]):
        raise ValueError("Independent QA did not return a verdict on the integrated commit")
    passed = qa["disposition"] == "Completed" and qa["outcomeCode"] == "passed"
    write(output / "stage.json", {"stage": "Done" if passed else "quality", "source": candidate["source"],
                                  "integrated": integrated, "passed": passed, "qaOutcome": qa["outcomeCode"]})
    if passed:
        return None, []
    return qa["summary"] + "\n" + "\n".join(qa["diagnostics"]), [verdict, qa]


def blocked_repair(author, previous_state):
    result_path = author / "result.json"
    if not result_path.is_file():
        return None
    result = read(result_path)["result"]
    outcome = result.get("value") or {}
    if result.get("succeeded") is True and outcome.get("disposition") == "Blocked" and outcome.get("outcomeCode") == "blocked":
        return {**previous_state, "stage": "development-repair", "passed": False, "repairOutcome": "blocked",
                "summary": outcome["summary"], "lastReviewedSource": previous_state["source"]}
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("author", "input", "cache", "output", "assembly-dir"):
        parser.add_argument("--" + key, type=Path, required=True)
    parser.add_argument("--url", required=True)
    parser.add_argument("--model", required=True)
    parser.add_argument("--qa-image", default="csweet/ticket-replay-qa:local")
    parser.add_argument("--max-repairs", type=int, default=3)
    parser.add_argument("--published-scenario", help="Use the developer's checkpoint-bound named scenario receipt")
    parser.add_argument("--review-history", type=Path, help="Prior review-input.json for a matched re-review on identical source")
    args = parser.parse_args()
    author, output = args.author.resolve(), args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    started = time.monotonic()
    runner = Path(__file__).resolve().parent
    prior = []
    if args.review_history:
        history = read(args.review_history)
        adopted = read(author / "candidate.json")
        if (adopted["source"], adopted["target"]) != (history["source"], history["target"]):
            raise ValueError("Matched review history belongs to another source or target")
        prior = history["priorOutcomes"]
    for attempt in range(args.max_repairs + 1):
        submission = output / f"submission-{attempt + 1}"
        feedback, outcomes = assess(args, author, submission, prior)
        state = read(submission / "stage.json")
        write(output / "stage.json", {**state, "submissions": attempt + 1, "model": args.model,
                                      "secondsAfterFirstGate": time.monotonic() - started})
        if feedback is None:
            return 0
        if attempt == args.max_repairs:
            return 2
        variant = submission / "feedback"
        variant.mkdir()
        brief = "" if args.published_scenario else (runner / "variants/automatic-gate/brief.txt").read_text(encoding="utf8")
        if state["stage"] == "pre-review":
            feedback += ("\nAfter fixing the verifier, run node /planner/check-submission.mjs prismBreakScenario "
                         "wall-bounce --gate --boot-probe --alternate-media from the workspace. "
                         "The clean case and each deliberately broken case must pass their independent expectations.")
        (variant / "brief.txt").write_text(brief + "\nRepair this retained submission.\n" + feedback, encoding="utf8")
        prior = [*prior, *outcomes]
        write(variant / "prior-outcomes.json", prior)
        previous, author = author, submission / "repair"
        extra = [] if args.published_scenario else ["--check", str(runner / "check-submission.mjs"),
                                                     "--pre-review", "prismBreakScenario", "wall-bounce"]
        memory = previous / "employee-memory.sqlite"
        if memory.is_file():
            extra.extend(["--memory", str(memory)])
        run = subprocess.run([sys.executable, str(runner / "run-replay.py"), "--input", str(args.input),
                  "--cache", str(args.cache), "--url", args.url, "--model", args.model, "--variant", str(variant),
                  "--output", str(author), "--resume", str(previous / "candidate.zip"), "--minutes", "120",
                  "--assembly-dir", str(args.assembly_dir), *extra])
        expected = "candidate.json" if args.published_scenario else "pre-review.json"
        if run.returncode not in (0, 2) or not (author / expected).is_file():
            if not (author / "candidate.json").exists() and (stop := blocked_repair(author, read(output / "stage.json"))):
                write(output / "stage.json", {**stop, "secondsAfterFirstGate": time.monotonic() - started})
                return 2
            raise RuntimeError(f"Adrian did not produce a gated publication. Inspect {author}")


if __name__ == "__main__":
    sys.exit(main())
