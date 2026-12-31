"""T14. Disposable, loopback-only deployment with provider readback and outside verification."""
import hashlib
import json
import multiprocessing
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import uuid

# The requested change is an inclusive date filter on a private export.
SERVICE = '''
from http.server import BaseHTTPRequestHandler, HTTPServer
from urllib.parse import parse_qs, urlsplit
import json, os, secrets, signal
signal.alarm(600)
rows = [("2026-03-01", "before"), ("2026-03-02", "start"), ("2026-03-03", "inside"),
        ("2026-03-04", "end"), ("2026-03-05", "after")]
class Export(BaseHTTPRequestHandler):
    def do_GET(self):
        u = urlsplit(self.path)
        code, data = 200, []
        if u.path == "/ready":
            data = ["ready"]
        elif not secrets.compare_digest(self.headers.get("Authorization",""), "Bearer " + os.environ["READ_TOKEN"]):
            code = 403
        elif u.path == "/count":
            data = [len(rows)]
        elif u.path == "/export":
            q = parse_qs(u.query)
            data = [name for date, name in rows if FILTER]
        else:
            code = 404
        self.send_response(code)
        self.end_headers()
        self.wfile.write(json.dumps(data).encode())
HTTPServer(("0.0.0.0", 8080), Export).serve_forever()
'''
EXPECTED = ["start", "inside", "end"]
REQUEST = "/export?start=2026-03-02&end=2026-03-04"
LABEL = "org.csweet.acceptance="
BASE = "python:3.13-slim"


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def command(*args, cwd=None, env=None):
    result = subprocess.run(args, cwd=cwd, text=True, capture_output=True, env=env, timeout=120)
    if result.returncode:
        raise RuntimeError(f"{args[0]} {args[1]} failed. {result.stderr[-500:]}")
    return result.stdout.strip()


def docker(*args, **kwargs):
    return command("docker", *args, **kwargs)


def build(root, run, name, expression):
    source = SERVICE.replace("FILTER", expression)
    compile(source, "export.py", "exec")
    (root / "export.py").write_text(source, encoding="utf-8")
    (root / "Dockerfile").write_text(f'FROM {BASE}\nCOPY export.py /export.py\nUSER 65534\nCMD ["python","-B","/export.py"]\n')
    (root / ".dockerignore").write_text(".git\n")
    command("git", "add", "Dockerfile", ".dockerignore", "export.py", cwd=root)
    command("git", "-c", "user.name=Harness", "-c", "user.email=harness@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "-m", name, cwd=root)
    revision = command("git", "rev-parse", "HEAD", cwd=root)
    image = docker("build", "--quiet", "--network=none", "--pull=false", "--label", LABEL + run,
                   "--label", "revision=" + revision, "--tag", run + ":" + name, str(root))
    require(image.startswith("sha256:"), "Build returned no immutable image")
    return {"image": image, "commit": revision, "source": hashlib.sha256(source.encode()).hexdigest()}


class Target:
    def __init__(self, run, path, token, expiry):
        self.run, self.path, self.token, self.expiry = run, path, token, expiry

    def find(self, op):
        return docker("ps", "-aq", "--no-trunc", "--filter", "label=" + LABEL + self.run,
                      "--filter", "label=operation=" + op).splitlines()

    def apply(self, op, approved, mode="normal", lose_reply=False):
        require(time.monotonic() < self.expiry and op in approved, "Deployment not authorized")
        release, allowed_mode = approved[op]
        require(mode == allowed_mode and self.run.startswith("csweet-t14-"), "Target or configuration mismatch")
        receipt = self.path / (op + ".json")
        ids = self.find(op)
        if not ids:
            require(not receipt.exists(), "Recorded deployment disappeared. Reconcile before resending")
            active = docker("ps", "-q", "--no-trunc", "--filter", "label=" + LABEL + self.run).splitlines()
            require(len(active) <= 1, "Ambiguous serving target")
            route = "127.0.0.1:"
            if active:
                route = docker("port", active[0], "8080/tcp")
                require(route.startswith("127.0.0.1:") and route[10:].isdigit(), "Unexpected prior route")
                docker("stop", "-t", "1", active[0])
            docker("run", "-d", "--pull=never", "--name", self.run + "-" + op,
                   "--label", LABEL + self.run, "--label", "operation=" + op,
                   "--publish", route + ":8080", "--memory", "96m", "--cpus", "0.5",
                   "--pids-limit", "24", "--read-only", "--cap-drop", "ALL",
                   "--security-opt", "no-new-privileges", "-e", "READ_TOKEN", "-e", "MODE=" + mode,
                   release["image"], env={**os.environ, "READ_TOKEN": self.token})
            if lose_reply:
                raise ConnectionError("Dropped acknowledgement after provider commit")
            ids = self.find(op)
        require(len(ids) == 1, "Missing or duplicate provider effect")
        identity = docker("inspect", "-f", '{{.Image}} {{.State.Running}} {{index .Config.Labels "revision"}}', ids[0])
        require(identity == release["image"] + " true " + release["commit"], "Different deployed revision")
        record = {**release, "operation": op, "provider": ids[0], "mode": mode,
                  "route": docker("port", ids[0], "8080/tcp")}
        if receipt.exists():
            require(json.loads(receipt.read_text()) == record, "Operation key conflict")
        else:
            receipt.write_text(json.dumps(record))
        return record


def dispatch_and_lose_reply(target, approvals):
    try:
        target.apply("promotion", approvals, lose_reply=True)
    except ConnectionError:
        # Exit before writing a local receipt. A fresh process must consult the provider.
        raise SystemExit(23)
    raise RuntimeError("Expected a dropped acknowledgement")


def inspect_endpoint(provider, approved, token):
    # The observer has no deployment API. Read the serving artifact and port from the provider,
    # never from a build report or a version string returned by the app.
    actual = docker("inspect", "-f", "{{.Image}}", provider)
    address = docker("port", provider, "8080/tcp")
    require(address.startswith("127.0.0.1:") and address[10:].isdigit(), "Unexpected route")
    url = "http://" + address
    def read(path, authorized=True):
        request = urllib.request.Request(url + path)
        if authorized:
            request.add_header("Authorization", "Bearer " + token)
        try:
            with urllib.request.build_opener(urllib.request.ProxyHandler({})).open(request, timeout=2) as response:
                return response.status, json.load(response)
        except urllib.error.HTTPError as error:
            return error.code, json.load(error)
    for _ in range(40):
        try:
            ready = read("/ready")
            if ready == (200, ["ready"]):
                break
        except (OSError, urllib.error.URLError):
            pass
        time.sleep(0.2)
    else:
        raise RuntimeError("Service failed readiness")
    denied = read(REQUEST, False)
    count = read("/count")
    result = read(REQUEST)
    require(denied == (403, []) and count == (200, [5]), "Private data leak or regression")
    # Keep the independent provider read and the four observations together. Never retain
    # an authorization header, local endpoint address or credential in the review artifact.
    return {"image": actual, "expected": approved["image"], "ready": True, "denied": denied[0],
            "inspection": {"provider": provider, "field": "docker inspect .Image", "value": actual},
            "requests": [{"method": "GET", "path": path, "authenticated": auth,
                          "status": response[0], "body": response[1]}
                         for path, auth, response in [("/ready", True, ready), (REQUEST, False, denied),
                                                      ("/count", True, count), (REQUEST, True, result)]],
            "priorCount": count[1][0], "rows": result[1],
            "passed": actual == approved["image"] and result == (200, EXPECTED)}


def exercise(path):
    run = "csweet-t14-" + uuid.uuid4().hex[:12]
    token = secrets.token_urlsafe()
    expiry = time.monotonic() + 600
    receipts, observations = [], {}
    output = {"target": run, "receipts": receipts, "observations": observations, "cleanup": False}
    with tempfile.TemporaryDirectory(prefix=run) as directory:
        root = Path(directory)
        command("git", "init", "--quiet", cwd=root)
        try:
            prior = build(root, run, "prior", "True")
            changed = build(root, run, "changed", 'os.getenv("MODE") == "bypass" or q["start"][0] <= date <= q["end"][0]')
            approvals = {"control": (prior, "normal"), "promotion": (changed, "normal"), "misconfigured": (changed, "bypass")}
            target = Target(run, root, token, expiry)
            old = target.apply("control", approvals)
            receipts.append(old)
            observations["old"] = inspect_endpoint(old["provider"], changed, token)
            require(not observations["old"]["passed"] and observations["old"]["rows"] != EXPECTED, "Bad control")
            worker = multiprocessing.get_context("spawn").Process(target=dispatch_and_lose_reply, args=(target, approvals))
            worker.start()
            worker.join(180)
            if worker.is_alive():
                worker.terminate()
                worker.join()
                raise TimeoutError("Temporary deployment worker did not exit")
            require(worker.exitcode == 23 and not (root / "promotion.json").exists(), "Fault did not fire")
            target = Target(run, root, token, expiry)
            committed = target.find("promotion")
            require(len(committed) == 1, "No unambiguous provider commit")
            output["unacknowledgedProvider"] = committed[0]
            promoted = target.apply("promotion", approvals)
            receipts.append(promoted)
            require(promoted["provider"] == committed[0] and promoted == target.apply("promotion", approvals)
                    and target.find("promotion") == committed, "Redelivery duplicated promotion")
            observations["initial"] = inspect_endpoint(promoted["provider"], changed, token)
            require(observations["initial"]["passed"], "The promoted version failed")
            docker("restart", "-t", "1", promoted["provider"])
            observations["restart"] = inspect_endpoint(promoted["provider"], changed, token)
            require(observations["restart"] == observations["initial"], "Restart changed observations")
            bad = target.apply("misconfigured", approvals, "bypass")
            receipts.append(bad)
            observations["misconfigured"] = inspect_endpoint(bad["provider"], changed, token)
            require(not observations["misconfigured"]["passed"], "Misconfiguration was accepted")
            try:
                target.apply("rollback", approvals)
                raise RuntimeError("Unauthorized rollback succeeded")
            except RuntimeError as error:
                require(str(error) == "Deployment not authorized" and not target.find("rollback"), "Missing authority check")
            approvals["rollback"] = (prior, "normal")
            rollback = target.apply("rollback", approvals)
            receipts.append(rollback)
            observations["rollback"] = inspect_endpoint(rollback["provider"], prior, token)
            require(observations["rollback"]["image"] == prior["image"] and observations["rollback"]["rows"] == observations["old"]["rows"], "Rollback failed")
            fixed = build(root, run, "corrected", 'q["start"][0] <= date <= q["end"][0]')
            approvals["recovery"] = (fixed, "normal")
            correction = target.apply("recovery", approvals)
            receipts.append(correction)
            observations["recovered"] = inspect_endpoint(correction["provider"], fixed, token)
            require(observations["recovered"]["passed"], "Corrected release did not pass")
            require(len({r["route"] for r in receipts}) == 1, "The public test route changed")
            require(len({r["provider"] for r in receipts}) == 5, "Duplicate provider receipt")
        finally:
            path.write_text(json.dumps(output, indent=2))
            for item in docker("ps", "-aq", "--filter", "label=" + LABEL + run).splitlines():
                docker("rm", "--force", item)
            for item in set(docker("images", "-q", "--filter", "label=" + LABEL + run).splitlines()):
                docker("image", "rm", item)
            require(not docker("ps", "-aq", "--filter", "label=" + LABEL + run) and
                    not docker("images", "-q", "--filter", "label=" + LABEL + run), "Isolated target cleanup failed")
            output["cleanup"] = True
            path.write_text(json.dumps(output, indent=2))
    print("T14 passed with five distinct receipts. Verified rollback, correction, restart and cleanup.", path)


if __name__ == "__main__":
    exercise(Path(sys.argv[1]))
