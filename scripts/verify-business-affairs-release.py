"""Stage only the reviewed public DLLs and manifests for the coordination tests."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import tarfile
import tempfile
from urllib.parse import urlsplit
from urllib.request import build_opener, HTTPRedirectHandler, Request

# Review the release and update this list deliberately. A replacement asset and
# matching replacement checksum must not silently become executable test inputs.
RELEASES = {
    "ChiefBusinessAffairsOfficer": ("0.3.2", "8bc0ddd50fdee6e6580459c469837f69cfc1464442a629e49ea2e0fa92626b74"),
    "BusinessAffairs.FormationCoordinator": ("0.1.1", "2278d4bce3daef1d04c0247c1164dd93ed9cc2684ec04cb32888fd71d5921f4d"),
    "BusinessAffairs.IPRecordsSpecialist": ("0.1.1", "3f8636fb781e2e079c2249eff705f01ec348818d8676e5fe9ce731a2152bca86"),
    "BusinessAffairs.RecordsCoordinator": ("0.1.1", "e9f453fae996b173cdd8287702816e5654246f521b5290e410e7ce29588ccd79"),
    "BusinessAffairs.PublicResearchSpecialist": ("0.1.1", "c601630cc0fffe3cf7f5fa0a29628136822f5f86db16708477da01b306a8ed53"),
    "BusinessAffairs.FilingCoordinator": ("0.1.1", "626ffd166bc8d678ffaf6b8422a1cdeaf9f3331ad9c79c0832f318a36d71fe12"),
}
PREVIOUS = ("0.3.1", "1289845af92b2a1ed3c989cad1432d93b1419bc1beb3c1854bb0983efc06b776")


class GitHubAssets(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        target = urlsplit(newurl)
        if target.scheme != "https" or target.netloc != "release-assets.githubusercontent.com":
            raise ValueError("Unexpected release redirect")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def download(url, limit):
    request = Request(url, headers={"User-Agent": "CSweet-BusinessAffairs-Release-Test"})
    with build_opener(GitHubAssets).open(request, timeout=60) as response:
        data = response.read(limit + 1)
        if response.status != 200 or not 0 < len(data) <= limit:
            raise ValueError("Unexpected release response")
        return data


def read_payload(archive, name):
    member = archive.getmember("payload/" + name)
    if not member.isfile() or not 0 < member.size <= 8 * 1024 * 1024:
        raise ValueError(f"Invalid payload for {name}")
    return archive.extractfile(member).read()


def stage(folder, repository, version, expected, previous=False):
    filename = f"{repository}-{version}-linux-x64.csab"
    url = f"https://github.com/CrosswiredStudios/{repository}/releases/download/v{version}/{filename}"
    checksum = download(url + ".sha256", 512).decode("ascii").split()
    if checksum != [expected, filename]:
        raise ValueError(f"Checksum file differs for {repository}")
    bundle = download(url, 32 * 1024 * 1024)
    if hashlib.sha256(bundle).hexdigest() != expected:
        raise ValueError(f"Release digest differs for {repository}")
    with tarfile.open(fileobj=io.BytesIO(bundle), mode="r:") as archive:
        manifest = read_payload(archive, "csweet-plugin.json")
        if json.loads(manifest)["version"] != version:
            raise ValueError(f"Unexpected version for {repository}")
        assembly = read_payload(archive, repository + ".dll")
        if previous:
            (folder / "previous").mkdir()
            (folder / "previous" / f"manager-{version}.dll").write_bytes(assembly)
            return
        (folder / (repository + ".dll")).write_bytes(assembly)
        if repository == "CSweet.Agent.BusinessAffairs.PublicResearchSpecialist":
            (folder / "HtmlAgilityPack.dll").write_bytes(read_payload(archive, "HtmlAgilityPack.dll"))
        (folder / "manifests" / (repository + ".json")).write_bytes(manifest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="A new directory, outside installed agent storage")
    output = parser.parse_args().output.absolute()
    if output.exists():
        parser.error("Choose a new directory to keep previous test inputs intact.")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as scratch:
        folder = Path(scratch) / "verified"
        (folder / "manifests").mkdir(parents=True)
        for suffix, (version, digest) in RELEASES.items():
            name = "CSweet.Agent." + suffix
            print(f"Checking {name} v{version}", flush=True)
            stage(folder, name, version, digest)
        print(f"Checking earlier manager v{PREVIOUS[0]} for the upgrade test", flush=True)
        stage(folder, "CSweet.Agent.ChiefBusinessAffairsOfficer", *PREVIOUS, previous=True)
        folder.rename(output)
    print(f"Verified {len(RELEASES)} current releases and one previous manager in {output}")


if __name__ == "__main__":
    main()
