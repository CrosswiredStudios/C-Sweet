"""Check synthetic AgentTestHost replies against browser output, offline.

python scripts/verify-return-forms.py <CSWEET_TEST_PACKET_DIR>
"""
import io
import logging
import runpy
import sys
import zipfile
from pathlib import Path

from pypdf import PdfReader

import return_form_layout

builder = runpy.run_path(str(Path(__file__).with_name("build-return-forms.py")))
check = builder["check"]
year = builder["YEAR"]
landmarks = return_form_layout.load(year)
verified = set()
files = {"1040": "Form-1040", "S1": "Schedule-1", "S2": "Schedule-2", "S3": "Schedule-3", "8812": "Schedule-8812",
         "S1A": "Schedule-1-A", "8995": "Form-8995", "8959": "Form-8959", "8960": "Form-8960",
         "SE-primary": "Schedule-SE-primary", "SE-spouse": "Schedule-SE-spouse",
         "1065": "Form-1065", "E": "Schedule-E", "K1": "Schedule-K-1"}


def verify(folder, example):
    reply = (folder / f"forms-{example}.txt").read_text(encoding="utf-8")
    rows = reply.split(f"CSWEET-{year}/1\n")[1].split("\nEND\n")[0].splitlines()
    with zipfile.ZipFile(folder / f"forms-{example}.zip") as archive:
        check(len(rows) == sum(n.startswith("Federal/") and n.endswith(".pdf") for n in archive.namelist()), example)
        regions = [line for line in reply.splitlines() if line.startswith("CSWEET-STATE/1 ")]
        check(len(regions) == sum(n.startswith("State/") and len(n) == len("State/XX.pdf") for n in archive.namelist()), example)
        for line in regions:
            _, code, scope, method, kind, *entries = line.split()
            fields = dict(item.split("=") for item in entries)
            raw = archive.read(f"State/{code}.pdf")
            doc = PdfReader(io.BytesIO(raw), strict=True)
            check(len(doc.pages) == 1 and kind == "STATE", code)
            text = doc.pages[0].extract_text()
            check(f"STATE WORKSHEET    /    {code}" in text and "DO NOT FILE" in text, code)
            check(b"CS26000" not in raw and b"/JavaScript" not in raw, code)
            canonical = doc.get_fields()
            nodes = builder["widgets"](doc, kind)
            for key, cell in builder["MAP"][kind].items():
                value = fields.pop(key, "")
                path, widget = nodes[cell]
                check(canonical[path]["/V"] == widget["/V"] == value, (code, key, path))
                check(f"({value:>13}) Tj".encode() in widget["/AP"]["/N"].get_data(), (code, key))
            if year == 2025 and code == "CA":
                for key in ("taxpayers", "dependents", "wages", "withheld", "estimates", "applied", "extension"):
                    fields.pop(key, None)
            check(not fields, (example, code))
            print(example, code, scope, method, len(nodes), "fields OK")
        copies = {}
        for row in rows:
            category, *entries = row.split()
            fields = dict(item.split("=") for item in entries)
            if category == "8959" and year == 2025:
                from decimal import Decimal
                old = fields.copy()
                fields.update({str(8+i):old[str(13+i)] for i in range(6)})
                fields.update({str(14+i):old[str(8+i)] for i in range(4)})
                fields["18"] = str(Decimal(old["12"]) + Decimal(old["18"]))
            copies[category] = copies.get(category, 0) + 1
            suffix = f"-{copies[category]:02}" if category in ("K1", "E") else ""
            name = files[category] + suffix
            kind = "SE" if category.startswith("SE-") else category
            raw = archive.read(f"Federal/{name}.pdf")
            check(b"CS26000" not in raw and b"/XFA" not in raw and b"/JavaScript" not in raw, name)
            doc = PdfReader(io.BytesIO(raw), strict=True)
            canonical = doc.get_fields()
            nodes = builder["widgets"](doc, kind)
            if kind in landmarks:
                # Schedule E rounds Letter to 611.976 by 791.968 points.
                for page in doc.pages:
                    check(not page.rotation and page.user_unit == 1, name)
                    for box in (page.mediabox, page.cropbox):
                        check(all(abs(a-b) <= 0.05 for a,b in zip(box, (0, 0, 612, 792), strict=True)), name)
                return_form_layout.verify_boxes(kind, builder["MAP"][kind], nodes, landmarks[kind])
                verified.add(kind)
            for line, key in builder["MAP"][kind].items():
                expected = fields.pop(line, "")
                path, widget = nodes[key]
                check(canonical[path]["/V"] == widget["/V"] == expected, (name, line, path))
                appearance = widget["/AP"]["/N"].get_data()
                check(f"({expected:>13}) Tj".encode() in appearance, (name, line, "appearance"))
            if kind == "1040":
                status = "/" + fields.pop("status")
                buttons = [a.get_object() for a in doc.pages[0]["/Annots"]
                           if a.get_object().get("/T", "").startswith("c1_8[")]
                check([w["/AS"] for w in buttons if w["/AS"] != "/Off"] == [status], name)
                check(all(w["/V"] == w["/AS"] and w["/AS"] in w["/AP"]["/N"] for w in buttons), name)
            check(not fields, (name, "unmapped"))
            check(all("DO NOT FILE" in page.extract_text() for page in doc.pages), name)
            print(example, name, len(doc.pages), "pages,", len(nodes), "fields OK")


def california(folder, example):
    # Independent oracles for the synthetic jobs, using 540/568 printed lines.
    member = 12000 if example == "north25" else 8000
    if example in ("north25", "south25"):
        expected = [("CA568", "CA-568", {"1":30000,"2":0,"3":800,"7":800,"12":800,
                      "16":0,"17":0,"K1b":20000,"IW17":30000})]
        expected += [("CAK1", f"CA-K-1-568-{index:02}", {"1b":ordinary})
                     for index,ordinary in enumerate((member, 20000-member),1)]
    else:
        high = example in ("household25", "qbi25")
        kids = 0 if example in ("wages25", "estimates25", "extension25") else 2
        agi = 168000 if high else 60000
        regular = 7440 if high else 750
        tax = max(0, regular - 306 - kids*475)
        extra = 800 if example == "estimates25" else 0
        paid = 1800 + extra
        expected = [("CA540", "CA-540", {"taxpayers":2,"personal":306,"dependents":kids,
                     "dependentCredit":kids*475,"11":306+kids*475,"12":120000 if high else 60000,
                     "13":agi,"14":0,"15":agi,"16":0,"17":agi,"18":11412,"19":agi-11412,
                     "31":regular,"32":306+kids*475,"33":tax,"35":tax,"48":tax,"62":0,"64":tax,
                     "71":1800,"72":extra or "","78":paid,"97":max(0,paid-tax),"100":max(0,tax-paid)})]
    with zipfile.ZipFile(folder / f"forms-{example}.zip") as archive:
        for kind, name, values in expected:
            raw = archive.read(f"State/{name}.pdf")
            check(b"/JavaScript" not in raw and b"/Launch" not in raw and b"/XFA" not in raw, name)
            doc = PdfReader(io.BytesIO(raw), strict=True)
            nodes = builder["widgets"](doc,kind)
            canonical = doc.get_fields()
            for key, cell in builder["MAP"][kind].items():
                value = str(0 if key in ("4ab","4bb","4cb") else values[key])
                path, widget = nodes[cell]
                check(canonical[path]["/V"] == widget["/V"] == value, (example,name,key))
                check(f"({value:>13}) Tj".encode() in widget["/AP"]["/N"].get_data(), (example,name,key))
            print(example,name,len(nodes),"fields OK")


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    if year == 2025:
        for case in ("estimates25", "extension25", "household25", "qbi25", "family25", "wages25", "north25", "south25"):
            verify(Path(sys.argv[1]), case)
            california(Path(sys.argv[1]), case)
    else:
        for case in ("household", "family", "partnership", "wage-lines", "member-lines", "split-lines",
                     "additional", "resident", "llc", "surtaxes", "activities"):
            verify(Path(sys.argv[1]), case)
    check(verified == landmarks.keys(), f"Untested printed forms {landmarks.keys() - verified}")
    print(year, sum(map(len, landmarks.values())), "printed box locations verified on", sorted(verified))
