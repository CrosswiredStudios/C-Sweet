"""Check the three public planning sources and IRS template. Drift requires review."""
import datetime
import hashlib
from html.parser import HTMLParser
from pathlib import Path
import re
import sys
from urllib.request import build_opener, HTTPRedirectHandler, Request


class RejectRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


class VisibleText(HTMLParser):
    def __init__(self):
        super().__init__()
        self.hidden = False
        self.parts = []

    def handle_starttag(self, tag, attrs):
        if tag in ("script", "style", "noscript"):
            self.hidden = True

    def handle_endtag(self, tag):
        if tag in ("script", "style", "noscript"):
            self.hidden = False

    def handle_data(self, data):
        if not self.hidden:
            self.parts.append(data)


def fingerprint(url):
    client = build_opener(RejectRedirect)
    request = Request(url, headers={"User-Agent": "CSweet-Source-Review/1.0"})
    with client.open(request, timeout=25) as response:
        data = response.read(5_000_001)
        if response.status != 200 or not 500 < len(data) <= 5_000_000:
            raise ValueError("Unexpected response")
    if url.endswith(".pdf"):
        if not data.startswith(b"%PDF-"):
            raise ValueError("Expected PDF")
    else:
        parser = VisibleText()
        parser.feed(data.decode("utf-8"))
        content = " ".join(" ".join(parser.parts).split())
        if "June 1" not in content or "Limited Liability" not in content:
            raise ValueError("Expected Delaware tax guidance")
        data = content.encode()
    return hashlib.sha256(data).hexdigest()


sources = {
    "https://www.irs.gov/pub/irs-pdf/fss4.pdf": "99ab6c63f717b1b99fa12e40f83b3658516526f2dfaf260304be0484afc4da84",
    "https://bpd.cdn.sos.ca.gov/bizfile/welcome-letter-llc.pdf": "43e4b27369ea3372177ee10329048568e4516aa0f2219dd9ab5082e1713848a9",
    "https://corp.delaware.gov/alt-entitytaxinstructions/": "6ee62a65356ce01e510ffbf41be6ab110e7a132ca8c43e035cd6fb852f3f5ad7",
    "https://sos.wyo.gov/Business/docs/HowToCreateAWyomingCompany.pdf": "8036a3cbeb3a0e28b9bf5f68562c2d884838af3b18919a5d338b6ddda6d22c80",
}
root = Path(__file__).resolve().parents[1] / "src"
module = root / "CSweet.Contracts/BusinessAffairs/AffairsSchedule.cs"
monitor = (root / "CSweet.Infrastructure/BusinessAffairs/AffairsSources.cs").read_text(encoding="utf-8")
code = module.read_text(encoding="utf-8")
date = re.search(r"LastReviewed = new\((\d+), (\d+), (\d+)\)", code)
reviewed = datetime.date(*map(int, date.groups()))
failed = False
if (datetime.datetime.now(datetime.timezone.utc).date() - reviewed).days > 90:
    print("Planning dates need a fresh source review.")
    failed = True
for source, expected in sources.items():
    try:
        digest = fingerprint(source)
        if (digest != expected or source not in monitor or expected not in monitor.lower()
                or (not source.endswith("fss4.pdf") and source not in code)):
            print(f"Review required {source} SHA-256 {digest}")
            failed = True
        else:
            print(f"Matched {source}")
    except Exception as exc:
        print(f"Check failed {source} {exc}")
        failed = True
sys.exit(1 if failed else 0)
