"""Reopen the synthetic FinanceWageDraftTests PDFs and check every form widget."""
import logging
import runpy
import sys
from pathlib import Path

from pypdf import PdfReader

builder = runpy.run_path(str(Path(__file__).with_name("build-wage-draft.py")))
check = builder["check"]
lines = builder["LINES"]


def verify(path, status, wages, standard, taxable, tax, withholding, overpaid, owed):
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
    values = [wages] * 5 + [standard] * 2 + [taxable] + [tax] * 5 + [withholding] * 3 + [overpaid, owed]
    for field, value in zip(lines.values(), values, strict=True):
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
    if "--handoff" in sys.argv:
        verify(folder / "synthetic.pdf", "Single", 62348, 16100, 46248, 5299, 6721, 1422, "")
