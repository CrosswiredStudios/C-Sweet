"""Run a live developer callback offline, forwarding only model requests to the configured endpoint."""
import argparse
import json
import os
from pathlib import Path
from datetime import datetime, timezone
import subprocess
import sys
import time
import urllib.error
import urllib.request
import uuid
from http.server import BaseHTTPRequestHandler, HTTPServer


def serve_model():
    # The container has no network interface except loopback. No host credentials or live board are mounted.
    class ModelRequest(BaseHTTPRequestHandler):
        def do_POST(self):
            if self.path != "/v1/chat/completions":
                self.send_error(404)
                return
            limit = 16 * 1024 * 1024
            if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
                body = bytearray()
                while True:
                    size = int(self.rfile.readline(128).split(b";", 1)[0].strip(), 16)
                    if size == 0:
                        break
                    if len(body) + size > limit:
                        self.send_error(413)
                        return
                    body.extend(self.rfile.read(size))
                    if self.rfile.read(2) != b"\r\n":
                        self.send_error(400)
                        return
            else:
                size = int(self.headers.get("Content-Length", 0))
                body = self.rfile.read(size) if 0 < size <= limit else b""
            if not body:
                self.send_error(413)
                return
            request = Path("/tmp/model-request")
            with request.with_suffix(".tmp").open("wb") as f:
                f.write(body)
            request.with_suffix(".tmp").replace(request)
            response = Path("/tmp/model-response")
            while not response.exists():
                time.sleep(0.1)
            data = response.read_bytes()
            response.unlink()
            status, content_type, body = data.split(b"\n", 2)
            self.send_response(int(status))
            self.send_header("Content-Type", content_type.decode("ascii"))
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    HTTPServer(("127.0.0.1", 8181), ModelRequest).serve_forever()


def replay(args):
    def docker(*cmd, **kwargs):
        return subprocess.run(["docker", *cmd], check=True, **kwargs)

    output = Path(args.output).resolve()
    output.mkdir(parents=True, exist_ok=False)
    name = "csweet-ticket-replay-" + uuid.uuid4().hex
    tools = Path(__file__).resolve().parent
    mounts = []
    for src, dst in [(args.input, "/input"), (args.cache, "/cache"), (args.variant, "/variant"),
                     (args.qa, "/integrated"),
                     (args.recovery_lease, "/recovery-lease.json"),
                     (args.resume, "/resume.zip"), (args.memory, "/employee-memory.sqlite"),
                     (args.check, "/planner/check-submission.mjs"),
                     (args.assembly_dir or tools / "bin/Release/net10.0", "/test"), (__file__, "/runner.py")]:
        if src:
            mounts += ["--mount", f"type=bind,src={Path(src).resolve()},dst={dst},readonly"]
    if args.resume and Path(args.resume).name == "candidate.zip":
        previous = Path(args.resume).resolve().parent
        if (previous / "candidate.bundle").is_file():
            for filename in ("candidate.json", "candidate.bundle", "result.json"):
                mounts += ["--mount", f"type=bind,src={previous / filename},dst=/previous/{filename},readonly"]
    script = """
        set -eu
        export HOME=/tmp/author
        export CSWEET_WORKSPACE_MAXIMUM_ARCHIVE_BYTES=8388608
        export CSWEET_WORKSPACE_MAXIMUM_EXPANDED_BYTES=268435456
        export CSWEET_WORKSPACE_MAXIMUM_FILE_COUNT=20000
        mkdir -p "$HOME" /tmp/results
        mkdir -p /run/csweet/workload/home /run/csweet/workload/cache /run/csweet/workload/tools/bin
        cp -r /cache /run/csweet/workload/cache/npm
        if [ "$CSWEET_REPLAY_TEST" = "Independent_QA_assesses_the_integrated_commit" ]; then
            mkdir -p /tmp/csweet-developer
            ln -s /run/csweet/workload/cache/npm /tmp/csweet-developer/.npm
            printf 'offline=true\nfund=false\naudit=false\n' > /tmp/csweet-developer/.npmrc
        fi
        printf 'offline=true\nfund=false\naudit=false\n' > /run/csweet/workload/home/.npmrc
        mkdir /tmp/restore-smoke
        (cd /tmp/restore-smoke && python3 -m zipfile -e /input/base.zip . &&
          HOME=/run/csweet/workload/home npm ci --offline --no-audit --no-fund --cache /run/csweet/workload/cache/npm)
        python3 /runner.py --serve &
        dotnet vstest /test/CSweet.TicketReplay.Tests.dll --Tests:"$CSWEET_REPLAY_TEST" --ResultsDirectory:/tmp/results
    """
    started_at = datetime.now(timezone.utc)
    started = time.monotonic()
    calls = 0
    docker("run", "-d", "--name", name, "--network", "none", "--cap-drop", "ALL",
           "--security-opt", "no-new-privileges", "--memory", "6g", "--pids-limit", "1024",
           "--shm-size", "512m", "--user", "1001:1001", "--tmpfs", "/run/csweet/workload:rw,mode=1777",
           "-e", "CSWEET_ISOLATED_REPLAY=1", "-e", "CSWEET_REPLAY_URL=http://127.0.0.1:8181/v1",
           "-e", "CSWEET_REPLAY_TEST=" + ("Independent_QA_assesses_the_integrated_commit" if args.qa
                                         else "Assigned_engineer_publishes_from_the_recorded_ticket"),
           "-e", "CSWEET_REPLAY_MODEL=" + args.model, *mounts, "--entrypoint", "sh", args.image, "-c", script)
    try:
        while docker("inspect", "-f", "{{.State.Running}}", name, capture_output=True).stdout.strip() == b"true":
            if time.monotonic() - started > args.minutes * 60:
                raise TimeoutError("Replay exceeded the trial time limit")
            take = subprocess.run(["docker", "exec", name, "sh", "-c",
                "test -f /tmp/model-request && mv /tmp/model-request /tmp/inflight && cat /tmp/inflight"], capture_output=True)
            if take.returncode:
                time.sleep(0.5)
                continue
            data = json.loads(take.stdout)
            if args.qa:
                from qa_model import completion_request, broker_reply
                data = completion_request(data, args.model)
            data["model"] = args.model
            url = args.url.rstrip("/") + "/chat/completions"
            headers = {"Content-Type": "application/json"}
            if args.key_variable:
                headers["Authorization"] = "Bearer " + os.environ[args.key_variable]
            req = urllib.request.Request(url, json.dumps(data).encode(), headers)
            before = time.monotonic()
            try:
                remaining = args.minutes * 60 - (time.monotonic() - started)
                stream = urllib.request.urlopen(req, timeout=max(1, remaining))
            except urllib.error.HTTPError as err:
                stream = err
            with stream:
                body = stream.read()
                packet = str(stream.status).encode() + b"\n" + stream.headers.get_content_type().encode() + b"\n" + body
            calls += 1
            elapsed = time.monotonic() - before
            with (output / "requests.jsonl").open("a", encoding="utf8") as log:
                metrics = {"call": calls, "http": stream.status, "elapsedSeconds": elapsed}
                if args.memory:
                    metrics["verificationLessonInContext"] = any(
                        "Source: memory episode " in str(message.get("content", ""))
                        for message in data.get("messages", []))
                if stream.status == 200:
                    reply = json.loads(body)
                    if args.qa:
                        metrics["tools"] = [c["function"]["name"] for c in
                                            reply["choices"][0]["message"].get("tool_calls") or []]
                        if data.get("response_format"):
                            with (output / "assessments.jsonl").open("a", encoding="utf8") as assessments:
                                print(json.dumps({"call": calls, "assessment": reply["choices"][0]["message"].get("content")}),
                                      file=assessments)
                        packet = b"200\napplication/json\n" + json.dumps(broker_reply(reply)).encode()
                    metrics["usage"] = reply.get("usage")
                    metrics["finishReason"] = reply["choices"][0].get("finish_reason")
                print(json.dumps(metrics), file=log)
            print(f"Model call {calls}, {stream.status}, {elapsed:.1f}s", flush=True)
            docker("exec", "-i", name, "sh", "-c",
                   "cat > /tmp/response.tmp && mv /tmp/response.tmp /tmp/model-response", input=packet)
        return int(docker("inspect", "-f", "{{.State.ExitCode}}", name, capture_output=True).stdout)
    finally:
        for filename in ["result.json", "candidate.json", "candidate.zip", "candidate.bundle", "checkpoint.zip", "qa.json", "recovery.json", "employee-memory.sqlite", "memory.jsonl"]:
            subprocess.run(["docker", "cp", f"{name}:/tmp/results/{filename}", str(output / filename)], capture_output=True)
        (output / "harness.log").write_bytes(docker("logs", name, stdout=subprocess.PIPE, stderr=subprocess.STDOUT).stdout)
        (output / "timing.json").write_text(json.dumps({"model": args.model, "startedAt": started_at.isoformat(),
            "finishedAt": datetime.now(timezone.utc).isoformat(), "calls": calls, "elapsedSeconds": time.monotonic()-started}))
        docker("rm", "-f", name, stdout=subprocess.DEVNULL)


if __name__ == "__main__":
    if sys.argv[1:] == ["--serve"]:
        serve_model()
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        for argument in ("input", "output", "cache", "url", "model"):
            parser.add_argument("--" + argument, required=True)
        parser.add_argument("--variant")
        parser.add_argument("--memory", help="Read-only employee memory from a prior isolated replay")
        parser.add_argument("--resume", help="Retained draft source archive for a separately timed recovery assignment")
        parser.add_argument("--check", help="Read-only acceptance command provided by the planner")
        parser.add_argument("--qa", help="Run independent QA on the integrated archive and review handoff in this directory")
        parser.add_argument("--recovery-lease", help="Fresh QA continuation dispatched by the isolated workflow test")
        parser.add_argument("--assembly-dir", help="Directory containing the built replay test assembly")
        parser.add_argument("--pre-review", nargs="+", metavar="HOOK_ARG",
                            help="Challenge the exact publication before technical review (hook key, event and optional event field/reset envelope)")
        parser.add_argument("--key-variable")
        parser.add_argument("--minutes", type=int, default=30)
        parser.add_argument("--image", default="csweet/chromium-ci-verification:local")
        args = parser.parse_args()
        status = replay(args)
        if status == 0 and args.qa and not (Path(args.output) / "qa.json").is_file():
            raise RuntimeError("QA worker did not return an agent outcome. Inspect harness.log for missing tests.")
        if status == 0 and args.pre_review:
            from pre_review import run_pre_review
            if not run_pre_review(args.output, args.cache, args.image, args.pre_review):
                status = 2
        sys.exit(status)
