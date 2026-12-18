"""Infrastructure helper sent only to a private Linux compute guest. No project code runs here."""
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import zipfile

job, action, *args = sys.argv[1:]
base = Path("/tmp") / ("csweet-job-" + job)
source = base / "input.zip"
workspace = base / "work"
result = base / "result.zip"


def check(ok, message):
    if not ok:
        raise ValueError(message)


def prepare():
    with zipfile.ZipFile(source) as archive:
        check(len(archive.infolist()) <= 4096, "file limit")
        manifest = hashlib.sha256()
        total = 0
        for entry in sorted(archive.infolist(), key=lambda f: f.filename.encode("utf-16-be")):
            if entry.is_dir():
                continue
            path = entry.filename
            check(all(p not in ("", ".", "..") for p in path.split("/")), "invalid source path")
            total += entry.file_size
            check(total <= 268435456, "input limit")
            data = archive.read(entry)
            manifest.update(f"{path}\0{len(data)}\0".encode())
            manifest.update(data)
            target = workspace / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        check(manifest.hexdigest() == args[0], "source mismatch")
    shutil.copyfile(workspace / args[1], base / "plan")


def execute(plan, step):
    mounts = []
    tools = {}
    for index, item in enumerate(plan.get("software", [])):
        origin = item["source"]
        if origin.startswith("repo:"):
            path = origin[5:]
            check(all(p not in ("", ".", "..") for p in path.split("/")), "invalid repository item")
            original = workspace / path
            check(original.resolve().is_relative_to(workspace), "invalid repository item")
            target = "/opt/approved/" + item["name"]
            check("/" not in item["name"] and item["name"] not in ("", ".", ".."), "invalid name")
        else:
            check(origin.startswith("guest:/"), "provide a pinned guest or repository file")
            target = origin[6:]
            check(target.startswith(("/bin/", "/lib/", "/lib64/", "/usr/bin/", "/usr/lib/", "/opt/"))
                  and all(p not in ("", ".", "..") for p in target[1:].split("/")), "invalid guest file")
            original = Path(target)
        check(original.is_file() and original.stat().st_size <= 268435456, "missing or oversized item")
        copy = base / ("item-" + str(index))
        if copy.exists():
            copy.unlink()
        shutil.copyfile(original, copy)
        with copy.open("rb") as handle:
            check(hashlib.file_digest(handle, "sha256").hexdigest() == item["integrity"], "item digest changed")
        copy.chmod(0o555 if item["kind"] == "tool" else 0o444)
        mounts.extend(["--ro-bind", str(copy), target])
        if item["kind"] == "tool":
            tools[item["name"]] = tools[target] = target
    argv = step["argv"]
    check(argv[0] in tools, "step needs an approved executable")
    command = ["/usr/bin/bwrap", "--die-with-parent", "--unshare-all", "--new-session",
               "--cap-drop", "ALL", "--clearenv", "--setenv", "PATH", "/bin:/usr/bin:/opt/approved",
               "--dev", "/dev", "--tmpfs", "/tmp", "--bind", str(workspace), "/work",
               "--chdir", "/work", *mounts, "--", tools[argv[0]], *argv[1:]]
    completed = subprocess.run(command, stdin=subprocess.DEVNULL, timeout=min(27, step.get("timeoutSeconds", 30)))
    sys.exit(completed.returncode)


def export(plan):
    total = 0
    count = 0
    with zipfile.ZipFile(result, "w", zipfile.ZIP_DEFLATED) as archive:
        for directory, folders, names in os.walk(workspace):
            for name in names:
                path = Path(directory) / name
                rel = path.relative_to(workspace).as_posix()
                if not any(rel == o["path"] if o["kind"] == "file" else
                           o["path"] == "." or rel.startswith(o["path"] + "/") for o in plan["outputs"]):
                    continue
                check(stat.S_ISREG(path.lstat().st_mode), "invalid output")
                total += path.stat().st_size
                count += 1
                check(total <= 67108864 and count <= 4096, "output limit")
                archive.write(path, rel)
    check(result.stat().st_size <= 16777216, "transfer limit")
    print(result.stat().st_size, hashlib.sha256(result.read_bytes()).hexdigest())


if action == "upload":
    if args[0] == "0":
        base.mkdir(mode=0o700)
    with source.open("ab") as stream:
        check(stream.tell() == int(args[0]), "offset mismatch")
        stream.write(base64.b64decode(args[1], validate=True))
elif action == "prepare":
    prepare()
elif action == "step":
    spec = json.loads((base / "plan").read_bytes())
    execute(spec, spec["steps"][int(args[0])])
elif action == "export":
    export(json.loads((base / "plan").read_bytes()))
elif action == "read":
    with result.open("rb") as stream:
        stream.seek(int(args[0]))
        sys.stdout.buffer.write(stream.read(6144))
else:
    raise ValueError("unknown operation")
