"""Disposable x86-64 VM transport for the real repository build integration test.

Run in the test container with no host mounts except this file, no network,
no devices and no privileged mode. QEMU TCG needs neither Hyper-V nor KVM.
"""
import base64
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tty


def guest():
    libc = ctypes.CDLL(None, use_errno=True)
    # initramfs is rootfs, which cannot be pivoted by bubblewrap. Move a
    # regular tmpfs into place in this disposable guest before starting it.
    if not os.environ.get("GUEST_ROOT"):
        os.mkdir("/newroot")
        if libc.mount(b"tmpfs", b"/newroot", b"tmpfs", 0, None):
            raise OSError(ctypes.get_errno(), "tmpfs")
        for name in os.listdir("/"):
            if name in ("newroot", "dev"):
                continue
            path = Path("/") / name
            dest = Path("/newroot") / name
            if path.is_dir():
                shutil.copytree(path, dest, symlinks=True)
            else:
                shutil.copyfile(path, dest)
                dest.chmod(0o755)
        os.mkdir("/newroot/dev")
        os.chdir("/newroot")
        if libc.mount(b".", b"/", None, 8192, None):
            raise OSError(ctypes.get_errno(), "switch root")
        os.chroot(".")
        os.chdir("/")
        os.execve("/init", ["/init"], {"GUEST_ROOT":"1", "PATH":"/usr/bin"})
    for kind, target in [(b"proc", b"/proc"), (b"sysfs", b"/sys"), (b"devtmpfs", b"/dev")]:
        if libc.mount(kind, target, kind, 0, None):
            raise OSError(ctypes.get_errno(), "mount")
    with open("/dev/ttyS0", "r+b", buffering=0) as serial:
        tty.setraw(serial)
        def send(value):
            serial.write(b"CSWEET " + json.dumps(value).encode() + b"\n")
        send(json.loads(Path("/inventory.json").read_bytes()))
        while True:
            message = bytearray()
            while True:
                line = serial.readline()
                if not line:
                    return
                message.extend(line[1:-1])
                if line[:1] == b".":
                    break
                serial.write(b"ACK\n")
            command = json.loads(base64.b64decode(message))
            if command is None:
                return
            if "verify" in command:
                program = Path("/tmp/built-program")
                program.write_bytes(base64.b64decode(command["verify"]))
                program.chmod(0o500)
                args = ["/usr/bin/bwrap", "--unshare-all", "--die-with-parent", "--cap-drop", "ALL",
                        "--ro-bind", str(program), "/demo", "--", "/demo"]
            else:
                assert command["executable"] == "/usr/bin/python3"
                assert command["arguments"][:3] == ["-I", "-S", "-c"]
                args = [command["executable"], *command["arguments"]]
            result = subprocess.run(args, cwd="/", stdin=subprocess.DEVNULL, capture_output=True, timeout=30)
            send({"exit": result.returncode, "output": base64.b64encode(result.stdout).decode(),
                  "error": result.stderr.decode(errors="replace")[:2048]})


def libraries(path):
    output = subprocess.check_output(["ldd", str(path)], text=True)
    return {Path(word) for word in output.split() if word.startswith("/")}


def host():
    root = Path("/tmp/guest")
    root.mkdir()
    for directory in ("proc", "sys", "dev", "tmp"):
        (root / directory).mkdir()
    def copy(path):
        dest = root / str(path).lstrip("/")
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, dest)
        dest.chmod(0o755)
    python = Path("/usr/bin/python3")
    bwrap = Path("/usr/bin/bwrap")
    stdlib = Path("/usr/lib/python%d.%d" % sys.version_info[:2])
    shutil.copytree(stdlib, root / str(stdlib)[1:], symlinks=True, ignore=shutil.ignore_patterns("__pycache__"))
    helpers = {python, bwrap}
    for binary in [python, bwrap, *(stdlib / "lib-dynload").glob("*.so")]:
        helpers.update(libraries(binary))
    tools = {Path("/usr/bin/as"), Path("/usr/bin/ld")}
    inventory = tools | set.union(*(libraries(binary) for binary in tools))
    items = []
    for path in sorted(inventory | helpers):
        copy(path)
        if path in inventory:
            items.append(dict(kind="tool" if path in tools or path.name.startswith("ld-linux-") else "library", name=path.name,
                              source="guest:" + str(path), version="sha256-" + hashlib.sha256(path.read_bytes()).hexdigest()[:16],
                              integrity=hashlib.sha256(path.read_bytes()).hexdigest(), purpose="Assemble and link the demo"))
    (root / "inventory.json").write_text(json.dumps(items))
    (root / "init").write_text("#!/usr/bin/python3 -I\n" + Path(__file__).read_text())
    (root / "init").chmod(0o755)
    with open("/tmp/initrd", "wb") as out:
        subprocess.run(["cpio", "--quiet", "-o", "-H", "newc"], cwd=root, stdout=out, check=True,
                       input="\n".join(str(p.relative_to(root)) for p in root.rglob("*")).encode() + b"\n")
    vm = subprocess.Popen(["qemu-system-x86_64", "-accel", "tcg", "-cpu", "max", "-m", "512",
                           "-nodefaults", "-no-reboot", "-display", "none", "-nic", "none",
                           "-serial", "stdio", "-kernel", "/boot/vmlinuz", "-initrd", "/tmp/initrd",
                           "-append", "console=ttyS0 quiet panic=1 rdinit=/init"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    def result():
        while line := vm.stdout.readline():
            if line.startswith(b"CSWEET "):
                print(line[7:].decode().strip(), flush=True)
                return
            print(line.decode(errors="replace").strip(), file=sys.stderr, flush=True)
        raise RuntimeError("guest stopped unexpectedly")
    try:
        result()
        for line in sys.stdin.buffer:
            message = base64.b64encode(line)
            for pos in range(0, len(message), 256):
                last = pos + 256 >= len(message)
                vm.stdin.write((b"." if last else b"+") + message[pos:pos+256] + b"\n")
                vm.stdin.flush()
                if not last and vm.stdout.readline().strip() != b"ACK":
                    raise RuntimeError("lost transport")
            result()
    finally:
        vm.terminate()
        vm.wait(timeout=5)


if os.getpid() == 1 and __file__ == "/init":
    try:
        guest()
    except BaseException:
        import traceback
        traceback.print_exc()
else:
    host()
