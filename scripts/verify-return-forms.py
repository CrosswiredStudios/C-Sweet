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

builder = runpy.run_path(str(Path(__file__).with_name("build-return-forms.py")))
check = builder["check"]
files = {"1040": "Form-1040", "S1": "Schedule-1", "S2": "Schedule-2", "8812": "Schedule-8812",
         "SE-primary": "Schedule-SE-primary", "SE-spouse": "Schedule-SE-spouse",
         "1065": "Form-1065", "E": "Schedule-E", "K1": "Schedule-K-1"}


def verify(folder, example):
    reply = (folder / f"forms-{example}.txt").read_text(encoding="utf-8")
    rows = reply.split("CSWEET-2026/1\n")[1].split("\nEND\n")[0].splitlines()
    with zipfile.ZipFile(folder / f"forms-{example}.zip") as archive:
        check(len(rows) == sum(n.endswith(".pdf") for n in archive.namelist()), example)
        copies = {}
        for row in rows:
            category, *entries = row.split()
            fields = dict(item.split("=") for item in entries)
            copies[category] = copies.get(category, 0) + 1
            suffix = f"-{copies[category]:02}" if category in ("K1", "E") else ""
            name = files[category] + suffix
            kind = "SE" if category.startswith("SE-") else category
            raw = archive.read(f"Federal/{name}.pdf")
            check(b"CS26000" not in raw and b"/XFA" not in raw and b"/JavaScript" not in raw, name)
            doc = PdfReader(io.BytesIO(raw), strict=True)
            canonical = doc.get_fields()
            nodes = builder["widgets"](doc, kind)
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


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    for case in ("household", "family", "partnership", "wage-lines", "member-lines", "split-lines"):
        verify(Path(sys.argv[1]), case)
