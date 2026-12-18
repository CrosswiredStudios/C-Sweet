"""Run inside a disposable Linux guest. Exercise the embedded helper and its transfer limits."""
import base64
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import unittest
import uuid
import zipfile


class ProjectJob(unittest.TestCase):
    def setUp(self):
        self.job = uuid.uuid4().hex
        self.helper = Path(sys.argv[1]).read_text() if len(sys.argv) > 1 else Path("project_job.py").read_text()

    def call(self, action, *args, expect_failure=False):
        result = subprocess.run([sys.executable, "-I", "-S", "-c", self.helper, self.job, action, *args],
                                capture_output=True, timeout=30)
        self.assertEqual(result.returncode == 0, not expect_failure, result.stderr)
        return result.stdout

    def prepare(self, bad=False):
        files = {
            "pipeline.json": json.dumps({"version": 1, "steps": [{"id": "test", "argv": ["test"]}],
                                         "outputs": [{"id": "demo", "kind": "static-site", "path": "web"}],
                                         "software": [{"kind": "tool", "name": "test", "source": "repo:bin/test",
                                                       "integrity": "0" * 64}]}).encode(),
            "web/index.html": b"data" * 8000, "bin/test": b"never execute",
        }
        manifest = hashlib.sha256()
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, "w") as source:
            for name, data in sorted(files.items()):
                manifest.update(f"{name}\0{len(data)}\0".encode())
                manifest.update(data)
                source.writestr(name, data)
        for offset in range(0, len(buffer.getvalue()), 16384):
            self.call("upload", str(offset), base64.b64encode(buffer.getvalue()[offset:offset + 16384]).decode())
        self.call("prepare", "0" * 64 if bad else manifest.hexdigest(), "pipeline.json", expect_failure=bad)

    def test_corrupt_manifest(self):
        self.prepare(True)

    def test_deny_changed_tool(self):
        self.prepare()
        self.call("step", "0", expect_failure=True)

    def test_round_trip(self):
        self.prepare()
        self.call("upload", "1", "QQ==", expect_failure=True)
        size, digest = self.call("export").decode().split()
        package = b"".join(self.call("read", str(i)) for i in range(0, int(size), 6144))
        self.assertEqual(hashlib.sha256(package).hexdigest(), digest)
        with zipfile.ZipFile(io.BytesIO(package)) as result:
            self.assertEqual(result.namelist(), ["web/index.html"])
            self.assertEqual(result.read("web/index.html"), b"data" * 8000)


if __name__ == "__main__":
    unittest.main(argv=sys.argv[:1])
