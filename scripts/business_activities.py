"""Stage the annual IRS/FTB partnership activity lists from local public instructions.

The normal build only reads the reviewed, pinned data. Staging never changes the
active edition or its pin. Names are search hints, not an inferred classification.
"""
import argparse
import hashlib
import html
import json
from pathlib import Path
import re

CATALOG = Path(__file__).with_name("return-forms") / "activities"
CODE = re.compile(r"[0-9]{6}")


def stage(year, federal, california, pages):
    from pypdf import PdfReader

    source = PdfReader(federal)
    text = "\n".join(source.pages[n-1].extract_text() for n in pages)
    ca = california.read_text(encoding="utf-8")
    if f"Form 1065 ({year})" not in text and f"Form 1065) ({year})" not in text and f"1065/{year}/" not in text:
        raise ValueError("Check Form 1065 edition")
    if not re.search(r"<title[^>]*>\s*" + str(year) + r"\b[^<]*568", ca, re.I):
        raise ValueError("Check Form 568 booklet edition")
    us_rows = re.findall(r"(?m)^([0-9]{6})[ \t]+([^\n]+)", text)
    ca_rows = re.findall(r"<dt>([0-9]{6})</dt>\s*<dd>(.*?)</dd>", ca, flags=re.S)
    if not us_rows or not ca_rows or any(len(rows) != len(dict(rows)) for rows in (us_rows, ca_rows)):
        raise ValueError("Check missing or duplicate activity codes")
    # The first IRS line may wrap. Reuse the reviewed state search term only
    # for matching codes. Keep the agency-specific sets distinct.
    us = {k: v.strip() for k, v in us_rows}
    state = {k: " ".join(html.unescape(v).split()) for k, v in ca_rows}
    shared = {k: v for k, v in state.items() if k in us}
    return dict(year=year, common=shared, federal={k: v for k, v in us.items() if k not in shared},
                california={k: v for k, v in state.items() if k not in shared})


def load(year, policy):
    if policy["method"] != "partnership-activity-v1" or not (
        policy["irs"] == f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf" and
        policy["ftb"] == f"https://www.ftb.ca.gov/forms/{year}/{year}-568-booklet.html"
    ):
        raise ValueError("Check activity code sources")
    text = (CATALOG / f"{year}.json").read_text(encoding="utf-8")
    if hashlib.sha256(text.encode()).hexdigest() != policy["sha256"]:
        raise ValueError("Review the activity code list")
    catalog = json.loads(text)
    if catalog.pop("year") != year or set(catalog) != {"common", "federal", "california"}:
        raise ValueError("Check activity code edition")
    seen = set()
    for table in catalog.values():
        for code, title in table.items():
            if code in seen or not CODE.fullmatch(code) or not title.strip() or "<" in title or ">" in title:
                raise ValueError("Invalid activity code entry")
            seen.add(code)
    for region in ("federal", "california"):
        if len(catalog["common"]) + len(catalog[region]) != policy[region]:
            raise ValueError("Check activity code count for " + region)
    return dict(policy, labels=catalog)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("year", type=int)
    cli.add_argument("federal_pdf", type=Path)
    cli.add_argument("california_html", type=Path)
    cli.add_argument("pages", nargs="+", type=int)
    args = cli.parse_args()
    result = stage(args.year, args.federal_pdf, args.california_html, args.pages)
    path = Path("artifacts/rule-review") / str(args.year) / "activities.json"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(result, ensure_ascii=False, sort_keys=True, indent=2) + "\n",
                    encoding="utf-8", newline="\n")
    print(path, hashlib.sha256(path.read_bytes()).hexdigest())
