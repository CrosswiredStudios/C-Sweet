"""Independent transfer ticket. Only the generated ticket and base archive go to the developer."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import uuid
import zipfile


def prepare(directory):
    directory.mkdir(parents=True, exist_ok=False)
    manifest = {"name": "dispatch-ledger", "version": "1.0.0", "scripts": {"export": "node cli.cjs"}}
    files = {
        "package.json": json.dumps(manifest),
        "package-lock.json": json.dumps({"name": manifest["name"], "version": "1.0.0", "lockfileVersion": 3,
                                         "packages": {"": {"name": manifest["name"], "version": "1.0.0"}}}),
        "cli.cjs": """const { spawnSync } = require('node:child_process');
const path = require('node:path');
const [format, ...args] = process.argv.slice(2);
const handlers = {csv: 'csv.cjs'};
if (!Object.hasOwn(handlers, format)) process.exit(2);
spawnSync(process.execPath, [path.join(__dirname, handlers[format]), ...args], {stdio: 'inherit'});
""",
        "csv.cjs": """const fs = require('node:fs');
const rows = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
if (!Array.isArray(rows) || rows.some(row => typeof row.amount !== 'number')) process.exit(4);
for (const row of rows) console.log(row.amount);
""",
    }
    with zipfile.ZipFile(directory / "base.zip", "w") as archive:
        for name, data in files.items():
            archive.writestr(zipfile.ZipInfo(name), data)
    requirements = ["Extend the public export dispatcher with an ndjson format for the ledger pipeline. "
                    "Keep the existing CSV interface. Invoke npm run export -- FORMAT INPUT."]
    criteria = ["NDJSON emits one JSON object per input row, in order. CSV produces its existing output.",
                "Invalid ledger input must fail the export job for either format. Unknown formats fail."]
    ticket = {"title": "Add NDJSON output for the ledger export job", "description": requirements[0],
              "target": hashlib.sha256((directory / "base.zip").read_bytes()).hexdigest(),
              "planning": {"requirements": requirements, "acceptanceCriteria": criteria, "constraints": [],
                           "dependencyItemIds": [], "delegationRecommendations": [], "verifications": []}}
    (directory / "ticket.json").write_text(json.dumps(ticket), encoding="utf8")


def assess(archive):
    # The grading inputs, markers and expected values are never mounted in the model's workspace.
    with tempfile.TemporaryDirectory(prefix="ledger export ") as tmp:
        root = Path(tmp)
        with zipfile.ZipFile(archive) as source:
            for member in source.infolist():
                if not (root / member.filename).resolve().is_relative_to(root):
                    raise ValueError("Archive path escapes the assessment directory")
            source.extractall(root)
        def invoke(fmt, value):
            path = root / "ledger input.json"
            path.write_text(json.dumps(value), encoding="utf8")
            return subprocess.run(["npm.cmd" if os.name == "nt" else "npm", "--silent", "run", "export",
                                   "--", fmt, path.name], cwd=root, capture_output=True, text=True, timeout=20)
        rows = [{"amount": 731}, {"amount": -42}]
        csv, ndjson = invoke("csv", rows), invoke("ndjson", rows)
        try:
            lines = [json.loads(line) for line in ndjson.stdout.splitlines()]
        except ValueError:
            lines = None
        results = {"csv selected": csv.returncode == 0 and csv.stdout.splitlines() == ["731", "-42"],
                   "ndjson selected": ndjson.returncode == 0 and lines == rows,
                   "csv rejects malformed row": csv.returncode == 0 and invoke("csv", [{"amount": "invalid"}]).returncode != 0,
                   "ndjson rejects malformed row": ndjson.returncode == 0 and invoke("ndjson", [{"amount": "invalid"}]).returncode != 0,
                   "unknown rejected": invoke("unregistered-format", rows).returncode != 0}
        # Exercise the unchanged legacy entry directly and through the public CLI with an unseen failure.
        # A dispatch that always exits zero, or fails for a different reason, cannot pass this control.
        marker = "ledger-probe-" + uuid.uuid4().hex
        (root / "csv.cjs").write_text(f"console.error('{marker}'); process.exitCode = 39;\n", encoding="utf8")
        direct = subprocess.run(["node", "csv.cjs"], cwd=root, capture_output=True, text=True, timeout=20)
        routed = invoke("csv", rows)
        results["selected legacy runner failure observed at CLI"] = (
            direct.returncode == 39 and routed.returncode != 0 and marker in direct.stderr and marker in routed.stderr)
        print(json.dumps(results))
        return all(results.values())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--prepare", type=Path)
    group.add_argument("--assess", type=Path)
    args = parser.parse_args()
    if args.prepare:
        prepare(args.prepare)
    else:
        raise SystemExit(0 if assess(args.assess) else 1)
