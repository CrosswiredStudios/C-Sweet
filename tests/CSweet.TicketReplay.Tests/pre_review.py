"""Check the published Git object in a fresh offline worker before dispatching review."""
import json
from pathlib import Path
import subprocess
import time


def run_pre_review(output, cache, image, hook_args):
    output = Path(output).resolve()
    candidate = json.loads((output / "candidate.json").read_text(encoding="utf8"))
    script = Path(__file__).with_name("check-submission.mjs").resolve()
    command = """
        set -eu
        export HOME=/tmp/replay
        mkdir -p "$HOME" /tmp/project
        cp -r /cache "$HOME/.npm"
        cd /tmp/project
        git init -q
        git fetch -q /candidate.bundle HEAD
        test "$(git rev-parse FETCH_HEAD)" = "$1"
        git checkout -q --detach FETCH_HEAD
        shift
        timeout -k 5s 120s npm ci --offline --no-audit --no-fund
        echo REPLAY_CHECK_BUILD
        timeout -k 5s 120s npm run build
        echo REPLAY_CHECK_TEST
        timeout -k 5s 300s npm test
        echo REPLAY_CHECK_BROWSER
        timeout -k 5s 720s node /probe.mjs "$@" --gate --boot-probe --alternate-media
    """
    args = ["docker", "run", "--rm", "--init", "--network", "none", "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges", "--user", "1001:1001",
            "--pids-limit", "1024", "--memory", "6g", "--shm-size", "512m"]
    for src, dst in [(output / "candidate.bundle", "/candidate.bundle"),
                     (Path(cache).resolve(), "/cache"), (script, "/probe.mjs")]:
        args += ["--mount", f"type=bind,src={src},dst={dst},readonly"]
    started = time.monotonic()
    with (output / "pre-review.log").open("wb") as log:
        result = subprocess.run([*args, "--entrypoint", "sh", image, "-c", command,
                                 "pre-review", candidate["source"], *hook_args], stdout=log, stderr=subprocess.STDOUT)
    receipt = {"source": candidate["source"], "target": candidate["target"], "exitCode": result.returncode,
               "elapsedSeconds": time.monotonic() - started, "passed": result.returncode == 0}
    if result.returncode:
        log_text = (output / "pre-review.log").read_text(encoding="utf8", errors="replace")
        for stage in ("BROWSER", "TEST", "BUILD"):
            marker = "REPLAY_CHECK_" + stage + "\n"
            if marker in log_text:
                receipt["failedCheck"] = stage.lower()
                receipt["diagnostic"] = log_text.rsplit(marker, 1)[1].strip()[-1800:]
                break
    (output / "pre-review.json").write_text(json.dumps(receipt), encoding="utf8")
    return receipt["passed"]
