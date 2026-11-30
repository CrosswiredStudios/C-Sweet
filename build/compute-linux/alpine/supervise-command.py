"""Supervise one command inside the Alpine compute VM using cgroup v2."""
import os
from pathlib import Path
import re
import select
import subprocess
import sys
import time


def main(group_id, seconds, workdir, executable, *arguments):
    if not re.fullmatch(r"[0-9a-f]{32}", group_id):
        raise ValueError("Invalid cgroup name")
    group = Path("/sys/fs/cgroup/csweet-compute") / group_id
    group.mkdir()
    try:
        # The child joins before exec, so even its first fork is contained.
        def enter_group():
            (group / "cgroup.procs").write_text(str(os.getpid()))

        child = subprocess.Popen(
            [executable, *arguments], cwd=workdir, stdin=subprocess.DEVNULL,
            env={"PATH": "/usr/bin:/bin", "HOME": workdir, "TMPDIR": "/run/csweet-compute"},
            preexec_fn=enter_group)
        deadline = time.monotonic() + int(seconds) + 5
        while child.poll() is None:
            if select.select([sys.stdin], [], [], 0.05)[0] or time.monotonic() >= deadline:
                break
    finally:
        (group / "cgroup.kill").write_text("1")
        deadline = time.monotonic() + 3
        while "populated 1" in (group / "cgroup.events").read_text():
            if time.monotonic() >= deadline:
                raise RuntimeError("Guest command cgroup is still populated")
            time.sleep(0.02)
        group.rmdir()
    status = child.wait()
    return status if status >= 0 else 128 - status


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
