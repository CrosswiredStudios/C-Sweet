"""Build the private browser draft resources from the two public IRS PDFs.

Use Python 3.13, pypdf 6.21.4 and reportlab. Run from the repository root:
python scripts/build-wage-draft.py path/to/f1040.pdf path/to/p1040.pdf
Recheck line numbers and visually inspect a generated draft before changing pins.
"""
import argparse
import hashlib
import json
import io
import logging
import struct
from pathlib import Path

from pypdf import PdfReader, PdfWriter
from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject as N, RectangleObject
from reportlab.pdfgen import canvas

SCRIPTS = Path(__file__).resolve().parent
ROOT = SCRIPTS.parent / "src/CSweet.TaxEngine.Forms/Forms"
# Ordered by form line. A template slot replaces both the field and its appearance.
LINES = {
    "1a": "f1_47", "1z": "f1_57", "9": "f1_73", "11a": "f1_75",
    "11b": "f2_01", "12e": "f2_02", "14": "f2_06", "15": "f2_07",
    "16": "f2_09", "18": "f2_11", "22": "f2_15", "24a": "f2_17",
    "24c": "f2_19", "25a": "f2_20", "25d": "f2_23", "33": "f2_34",
    "34": "f2_35", "37": "f2_40"
}
STATUS = {"c1_8[0]": "Single", "c1_8[1]": "Joint"}


def check(ok, reason):
    if not ok:
        raise ValueError(reason)


def source(filename, expected):
    data = Path(filename).read_bytes()
    check(hashlib.sha256(data).hexdigest() == expected, "Unreviewed IRS edition")
    return PdfReader(io.BytesIO(data))


def fields(reader):
    names = reader.get_fields()
    by_id = {f.indirect_reference.idnum: name for name, f in names.items()}
    mapping = {}
    for page in reader.pages:
        for ref in page["/Annots"]:
            obj = ref.get_object()
            name = by_id[ref.idnum]
            check(obj["/Subtype"] == "/Widget" and name.endswith("." + obj["/T"]), name)
            check(ref in obj["/Parent"]["/Kids"], "Unlinked widget")
            # The two filing status boxes and the amount fields must be unique.
            status = obj["/T"] in STATUS and name == "topmostSubform[0].Page1[0]." + obj["/T"]
            if status or obj["/T"].split("[")[0] in LINES.values():
                check(obj["/T"] not in mapping, name)
                mapping[obj["/T"]] = (name, obj)
    check(len(mapping) == len(LINES) + len(STATUS), "Incomplete field map")
    return mapping


def template(reader):
    fields(reader)
    root = reader.root_object
    # This separate review copy uses only AcroForm data. Do not retain scripts,
    # XML form state or Reader usage rights from the original PDF.
    for key in ("/Names", "/Perms", "/OpenAction"):
        root.pop(key, None)
    root["/AcroForm"].pop("/XFA")
    writer = PdfWriter()
    writer.clone_document_from_reader(reader)
    writer.add_metadata({"/Title": "2026 Form 1040 - Wage review draft - DO NOT FILE"})
    form = writer.root_object["/AcroForm"]
    font = DictionaryObject({N("/Type"): N("/Font"), N("/Subtype"): N("/Type1"),
                             N("/BaseFont"): N("/Courier-Bold")})
    form["/DR"]["/Font"][N("/DraftMono")] = writer._add_object(font)
    for page in writer.pages:
        buffer = io.BytesIO()
        overlay = canvas.Canvas(buffer, pagesize=(612, 792), invariant=1)
        overlay.setFillColorRGB(0.65, 0.09, 0.07)
        overlay.setFont("Helvetica-Bold", 10)
        overlay.drawCentredString(306, 775, "C-SWEET   /   WAGE REVIEW DRAFT     -     INCOMPLETE     -     DO NOT FILE")
        overlay.rotate(90)
        overlay.drawCentredString(385, -24, "DRAFT ONLY     /     NOT FOR FILING     /     VERIFY ALL ENTRIES")
        overlay.save()
        page.merge_page(PdfReader(buffer).pages[0])

    widgets = fields(writer)
    markers = {}
    for line, field in LINES.items():
        name, obj = widgets[field + "[0]"]
        check(obj["/FT"] == "/Tx" and not obj.get("/V") and obj["/Q"] == 2, name)
        markers[name] = (f"CS26{line:0>4}", "/DraftMono", 9)
    writer.update_page_form_field_values(None, markers, auto_regenerate=False)
    for field, kind in STATUS.items():
        name, obj = widgets[field]
        check(obj.get("/AS") == "/Off" and obj["/FT"] == "/Btn", name)
        on = N("/1" if kind == "Single" else "/2")
        check(on in obj["/AP"]["/N"], name)
        # Avoid relying on an installed ZapfDingbats glyph in the PDF reader.
        # Both states need a normal appearance even on systems without that font.
        normal = obj["/AP"]["/N"]
        for state, path in [(on, b"0 0 0.8 RG 1.4 w 1 4 m 3 1.5 l 7 6.5 l S"), (N("/Off"), b"")]:
            stream = DecodedStreamObject()
            stream.update({N("/Type"): N("/XObject"), N("/Subtype"): N("/Form"),
                           N("/BBox"): RectangleObject([0, 0, 8, 8])})
            stream.set_data(b"q " + path + b" Q\n")
            normal[state] = writer._add_object(stream)
        obj[N("/AS")] = obj[N("/V")] = N("/Draft" + kind)

    stream = io.BytesIO()
    writer.write(stream)
    data = stream.getvalue()
    check(b"/JavaScript" not in data and b"/XFA" not in data, "Active form content")
    for slot, _, _ in markers.values():
        check(data.count(("(" + slot + ")").encode()) == 2, f"Appearance mismatch {slot}")
    return data


def tables(reader):
    rows = {}
    for page in reader.pages[2:13]:
        for text in page.extract_text().splitlines():
            nums = text.replace(",", "").split()
            if len(nums) == 6 and all(n.isdigit() for n in nums):
                low, high, single, joint, _, _ = map(int, nums)
                if high == low + 50:
                    check(low not in rows, "Duplicate tax table cell")
                    rows[low] = struct.pack("<HH", single, joint)
    intervals = range(3000, 100000, 50)
    check(set(rows) == set(intervals), "Missing ordinary tax rows")
    return b"".join(rows[i] for i in intervals)


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("form", type=Path)
    parser.add_argument("table", type=Path)
    parser.add_argument("--check", action="store_true", help="Verify both embedded resources without writing files")
    args = parser.parse_args()
    profile = json.loads((SCRIPTS / "return-forms/2026.json").read_text(encoding="utf-8"))
    form_name, form_pin = profile["Sources"]["1040"]
    table_name, table_pin = profile["Tables"]["US"]
    check(profile["Year"] == 2026 and (form_name, table_name) == ("f1040", "p1040"), "Wrong wage edition")
    form = source(args.form, form_pin.lower())
    table = source(args.table, table_pin.lower())
    for filename, output in [("WageForm2026.bin", template(form)), ("TaxTable2026.bin", tables(table))]:
        if args.check:
            check((ROOT / filename).read_bytes() == output, f"{filename} does not match the reviewed edition")
        else:
            ROOT.mkdir(parents=True, exist_ok=True)
            (ROOT / filename).write_bytes(output)
        print(filename, len(output), hashlib.sha256(output).hexdigest())
