"""Fetch public, pinned inputs for the return-form build. No taxpayer data is needed."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import re
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
MAX_BYTES = 16 * 1024 * 1024


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *unused):
        return None


def unique(pairs):
    fields = dict(pairs)
    if len(pairs) != len(fields):
        raise ValueError("Duplicate manifest property")
    return fields


def plan(year):
    profile = ROOT / "scripts" / "return-forms" / f"{year}.json"
    data = json.loads(profile.read_text(encoding="utf-8"), object_pairs_hook=unique)
    if data["Schema"] != 1 or data["Year"] != year or not data["Sources"] or not data["Tables"]:
        raise ValueError("Missing annual source manifest")
    result = {}
    for name, digest in [*data["Sources"].values(), *data["Tables"].values(), *data.get("Attachments", {}).values()]:
        if name in result or not re.fullmatch(r"[A-F0-9]{64}", digest):
            raise ValueError("Invalid or duplicate reviewed source")
        if re.fullmatch(r"(?:f[0-9a-z]+|p1040)", name) or year == 2025 and name == "p946":
            urls = (f"https://www.irs.gov/pub/irs-prior/{name}--{year}.pdf",
                    f"https://www.irs.gov/pub/irs-pdf/{name}.pdf")
            if year == 2026:
                urls = urls[::-1]
        elif name in ("ca3522", "ca3582-e-file", "ca3588", "ca3801", "ca540-ca", "ca540-p", "ca3506", "ca540", "ca568", "ca568-k-1", "ca540-taxtable", "540-taxtable"):
            urls = (f"https://www.ftb.ca.gov/forms/{year}/{year}-{name.removeprefix('ca')}.pdf",)
        else:
            raise ValueError(f"No approved URL for {name}")
        result[name] = (digest, urls)
    return result


def verify(raw, digest):
    if not raw.startswith(b"%PDF-") or len(raw) > MAX_BYTES or hashlib.sha256(raw).hexdigest().upper() != digest:
        raise ValueError("unrecognized PDF revision or content")


def download(url):
    with urllib.request.build_opener(NoRedirect()).open(url, timeout=40) as response:
        if response.geturl() != url or response.status != 200:
            raise ValueError("unexpected HTTP response")
        return response.read(MAX_BYTES + 1)


def ensure(folder, name, digest, urls, offline, fetch=download):
    path = folder / (name + ".pdf")
    if path.is_symlink():
        raise ValueError("linked file")
    if path.exists():
        if not path.is_file() or path.stat().st_size > MAX_BYTES:
            raise ValueError("invalid local input")
        verify(path.read_bytes(), digest)
        return "verified"
    if offline:
        raise FileNotFoundError("missing from offline cache")
    reasons = []
    for url in urls:
        try:
            raw = fetch(url)
            verify(raw, digest)
        except (OSError, ValueError) as exc:
            reasons.append(f"{url}: {exc}")
            continue
        # No overwrite, even if a second build populated the cache concurrently.
        with tempfile.NamedTemporaryFile(dir=folder, delete=False) as temp:
            tmp = Path(temp.name)
            try:
                temp.write(raw)
                temp.close()
                try:
                    # Windows rename fails on an existing destination. POSIX
                    # rename replaces it, so publish with a hard link there.
                    if os.name == "nt":
                        os.rename(tmp, path)
                    else:
                        os.link(tmp, path)
                except FileExistsError:
                    if path.is_symlink() or path.stat().st_size > MAX_BYTES:
                        raise ValueError("unexpected concurrent write")
                    verify(path.read_bytes(), digest)
            finally:
                temp.close()
                tmp.unlink(missing_ok=True)
        return "fetched"
    raise ValueError(" | ".join(reasons))


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--year", type=int, required=True, choices=(2025, 2026))
    cli.add_argument("--output", type=Path)
    cli.add_argument("--offline", action="store_true", help="Validate only. Never request files.")
    args = cli.parse_args()
    folder = args.output or ROOT / "artifacts" / "public-forms" / str(args.year)
    if folder.is_symlink():
        raise SystemExit("Refusing a linked output directory")
    folder.mkdir(parents=True, exist_ok=True)
    sources = plan(args.year)

    def acquire(item):
        name, (digest, urls) = item
        try:
            return True, f"{name}: {ensure(folder, name, digest, urls, args.offline)}"
        except (OSError, ValueError) as exc:
            return False, f"{name}: {exc}"

    with ThreadPoolExecutor(max_workers=4) as worker:
        results = list(worker.map(acquire, sources.items()))
    for _, message in results:
        print(message)
    if not all(ok for ok, _ in results):
        raise SystemExit("Unverified input. Review the edition or choose a clean folder. Existing files were preserved.")
    print(f"Verified {len(results)} public files for {args.year} in {folder}")


if __name__ == "__main__":
    main()
