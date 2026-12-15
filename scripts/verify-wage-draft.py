"""Reopen the synthetic FinanceWageDraftTests PDFs and check every form widget."""
import logging
import runpy
import sys
from pathlib import Path

from pypdf import PdfReader

builder = runpy.run_path(str(Path(__file__).with_name("build-wage-draft.py")))
check = builder["check"]
# Deliberately independent of the generated layout. A bad change to the
# annual field map must not change the expected line positions as well.
locations = {"1a": "f1_47", "1z": "f1_57", "9": "f1_73", "11a": "f1_75",
             "11b": "f2_01", "12e": "f2_02", "14": "f2_06", "15": "f2_07",
             "16": "f2_09", "18": "f2_11", "22": "f2_15", "24a": "f2_17",
             "24c": "f2_19", "25a": "f2_20", "25d": "f2_23", "26": "f2_24",
             "33": "f2_34", "34": "f2_35", "35a": "f2_36", "36": "f2_39", "37": "f2_40"}
check(builder["LINES"] == locations, "Review 2026 line positions against the IRS original")
check(builder["STATUS"] == {"c1_8[0]": "Single", "c1_8[1]": "Joint"}, "Check filing status map")


def verify(path, status, wages, standard, taxable, tax, withholding, overpaid, owed, *, estimates="", refund="", applied=""):
    reader = PdfReader(path, strict=True)
    root = reader.root_object
    check(len(reader.pages) == 2 and not reader.is_encrypted, "Unexpected page count or encryption")
    check(not any(k in root for k in ["/OpenAction", "/Perms", "/Names"]), "Active content")
    form = root["/AcroForm"]
    check("/XFA" not in form and form["/NeedAppearances"].value is False, "Unexpected form state")
    canonical = reader.get_fields()
    widgets = builder["fields"](reader)
    check(sum(len(p["/Annots"]) for p in reader.pages) == 207, "Unexpected widget count")
    for page in reader.pages:
        check("DO NOT FILE" in page.extract_text(), "Missing visible draft warning")
    expected = {name for name, _ in widgets.values()}
    check({k for k, v in canonical.items() if v.get("/V") is not None} == expected,
          "Unexpected value outside the wage fields")
    for key, label in builder["STATUS"].items():
        name, widget = widgets[key]
        state = ("/1" if label == "Single" else "/2") if label == status else "/Off"
        check(canonical[name]["/V"] == widget["/V"] == widget["/AS"] == state, name)
        drawing = widget["/AP"]["/N"][state].get_data()
        check(bool(drawing) and (b" l S" in drawing) == (label == status), name)
    total = withholding + (estimates or 0)
    check((overpaid or 0) == max(0, total - tax) and (owed or 0) == max(0, tax - total), "Wrong settlement")
    if refund != "" or applied != "":
        check(overpaid and (refund or 0) + (applied or 0) == overpaid, "Allocation exceeds available funds")
    values = ([wages] * 5 + [standard] * 2 + [taxable] + [tax] * 5 + [withholding] * 2 +
              [estimates, total, overpaid, refund, applied, owed])
    for field, value in zip(locations.values(), values, strict=True):
        name, widget = widgets[field + "[0]"]
        check(canonical[name]["/V"] == widget["/V"] == str(value), name)
        check(f"({str(value):>8}) Tj".encode() in widget["/AP"]["/N"].get_data(), name)
    print(f"{path.name} passed for both pages and all 207 widgets")


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    folder = Path(sys.argv[1])
    verify(folder / "single.pdf", "Single", 62301, 16100, 46201, 5299, 6500, 1201, "")
    verify(folder / "equal.pdf", "Single", 62301, 16100, 46201, 5299, 5299, "", "")
    verify(folder / "joint.pdf", "Joint", 90001, 32200, 57801, 6443, 1234, "", 5209)
    verify(folder / "estimates-due.pdf", "Joint", 90001, 32200, 57801, 6443, 1234, "", 5001, estimates=208)
    verify(folder / "estimates-equal.pdf", "Joint", 90001, 32200, 57801, 6443, 1234, "", "", estimates=5209)
    verify(folder / "apply-all.pdf", "Joint", 90001, 32200, 57801, 6443, 1234, 250, "", estimates=5459, refund=0, applied=250)
    verify(folder / "refund-all.pdf", "Joint", 90001, 32200, 57801, 6443, 1234, 250, "", estimates=5459, refund=250)
    if "--handoff" in sys.argv:
        verify(folder / "synthetic-split.pdf", "Single", 62348, 16100, 46248, 5299, 6721, 2518, "",
               estimates=1096, refund=1618, applied=900)
        verify(folder / "synthetic.pdf", "Single", 62348, 16100, 46248, 5299, 6721, 1422, "")
