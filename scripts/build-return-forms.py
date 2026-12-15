"""Build the browser review kit offline from pinned agency AcroForms.

Use Python 3.13, pypdf 6.21.4 and reportlab 4.4.9 from the repo root.
python scripts/fetch-return-sources.py --year 2025
python scripts/build-return-forms.py artifacts/public-forms/2025 --year 2025 --check
Use only reviewed IRS and FTB blank forms. Never provide returns.
"""
import hashlib
import io
import logging
import sys
import zipfile
from pathlib import Path

from pypdf import PdfReader, PdfWriter
from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject as N, NumberObject, RectangleObject
from reportlab.pdfgen import canvas
from reportlab.lib.colors import HexColor

from return_form_fields import check, mapped_widgets, profile


YEAR = int(sys.argv[sys.argv.index("--year")+1]) if "--year" in sys.argv else 2026
PINS, MAP = profile(YEAR)


def widgets(document, kind):
    return mapped_widgets(document, kind, MAP[kind])


def status(writer):
    for ref in writer.pages[0]["/Annots"]:
        obj = ref.get_object()
        if not obj["/T"].startswith("c1_8["):
            continue
        normal = obj["/AP"]["/N"]
        on = next(key for key in normal if key != "/Off")
        check(on in ("/1", "/2", "/3", "/4", "/5") and obj["/AS"] == "/Off", on)
        for state, path in [(on, b"0 0 0.8 RG 1.4 w 1 4 m 3 1.5 l 7 6.5 l S"), (N("/Off"), b"")]:
            stream = DecodedStreamObject()
            stream.update({N("/Type"): N("/XObject"), N("/Subtype"): N("/Form"),
                           N("/BBox"): RectangleObject([0, 0, 8, 8])})
            stream.set_data(b"q " + path + b" Q\n")
            normal[state] = writer._add_object(stream)
        obj[N("/AS")] = obj[N("/V")] = N("/Choice" + on[1:])


def state_page():
    buffer = io.BytesIO()
    page = canvas.Canvas(buffer, pagesize=(612, 792), invariant=1, pageCompression=0)
    navy = HexColor("#102D43")
    teal = HexColor("#00685D")
    pale = HexColor("#EAF4F2")
    def label(x, y, message, color=navy, size=10, font="Helvetica"):
        page.setFillColor(color)
        page.setFont(font, size)
        page.drawString(x, y, message)
    label(47, 735, f"{YEAR}    /    STATE WORKSHEET    /    ZZ", teal, 11, "Helvetica-Bold")
    label(46, 703, "Tax and payment reconciliation", navy, 23, "Helvetica-Bold")
    label(47, 681, "CALCULATION-METHOD-AND-SCOPE-MARKER-2026", teal, 10, "Helvetica-Bold")
    label(47, 658, "Amounts in USD. Blank fields require separate review or do not apply. See the state notes for sources.")
    labels = [
        "Federal adjusted gross income", "State subtractions", "State additions", "State adjusted gross income",
        "State deduction", "Taxable base", "Regular tax before credits", "Nonrefundable credits",
        "California behavioral health services tax", "Other additional taxes", "California income from Schedule IW",
        "Regular annual tax", "LLC fee", "Total state liability", "Payments, withholding and refundable credits",
        "Overpayment before allocation", "Balance before penalties and interest"]
    y = 623
    for index, text in enumerate(labels, 1):
        section = {1: "01    RESIDENT INCOME", 7: "02    RESIDENT TAX", 11: "03    CALIFORNIA LLC", 14: "04    SETTLEMENT"}
        if index in section:
            page.setFillColor(pale)
            page.rect(45, y-6, 521, 20, fill=1, stroke=0)
            label(51, y, section[index], teal, 9, "Helvetica-Bold")
            y -= 23
        label(52, y, text, navy, 10, "Helvetica-Bold" if index in (6, 14, 16, 17) else "Helvetica")
        page.acroForm.textfield(name=f"f1_{index}[0]", tooltip=text, x=418, y=y-3, width=142, height=15,
                                borderWidth=0, fontSize=9, fillColor=HexColor("#F3F6F9"), maxlen=13)
        y -= 22
    label(47, 104, "This C-Sweet worksheet is not an agency return. Verify all applicable state forms and attachments.", teal, 10, "Helvetica-Bold")
    label(47, 85, "Check residency, sourcing, dependent and exemption limits, local obligations, elections and estimates.")
    label(47, 68, "A calculated balance does not initiate a payment, refund or electronic filing.")
    page.showPage()
    page.save()
    return buffer.getvalue()


def build(kind, source):
    if kind != "STATE":
        check(hashlib.sha256(source).hexdigest().upper() == PINS[kind][1], f"Unreviewed edition of {kind}")
    reader = PdfReader(io.BytesIO(source))
    widgets(reader, kind)
    for key in ("/Names", "/Perms", "/OpenAction"):
        reader.root_object.pop(key, None)
    reader.root_object["/AcroForm"].pop("/XFA", None)
    if kind.startswith("CA"):
        for page in reader.pages:
            page.pop("/AA", None)
            for widget in page.get("/Annots", []):
                obj = widget.get_object()
                obj.pop("/AA", None)
                obj.pop("/A", None)
    writer = PdfWriter()
    writer.clone_document_from_reader(reader)
    writer.add_metadata({"/Title": f"{YEAR} {kind} - Incomplete review - DO NOT FILE"})
    font = DictionaryObject({N("/Type"): N("/Font"), N("/Subtype"): N("/Type1"),
                             N("/BaseFont"): N("/Courier-Bold")})
    writer.root_object["/AcroForm"]["/DR"]["/Font"][N("/DraftMono")] = writer._add_object(font)
    for page in writer.pages:
        buffer = io.BytesIO()
        overlay = canvas.Canvas(buffer, pagesize=(612, 792), invariant=1)
        overlay.setFillColorRGB(0.65, 0.09, 0.07)
        overlay.setFont("Helvetica-Bold", 10)
        overlay.drawCentredString(306, 775, "C-SWEET   /   REVIEW DRAFT     -     INCOMPLETE     -     DO NOT FILE")
        overlay.rotate(90)
        overlay.drawCentredString(385, -24, "DRAFT ONLY     /     NOT FOR FILING     /     VERIFY ALL ENTRIES")
        overlay.save()
        page.merge_page(PdfReader(buffer).pages[0])
    fields = widgets(writer, kind)
    markers = {}
    for i, key in enumerate(MAP[kind].values()):
        name, obj = fields[key]
        check(not obj.get("/V") and (kind == "STATE" or kind.startswith("CA") or obj.get("/Q") in (1, 2)), name)
        obj[N("/Q")] = NumberObject(2)
        markers[name] = (f"CS26{i:09}", "/DraftMono", 8)
    writer.update_page_form_field_values(None, markers, auto_regenerate=False)
    if kind == "1040":
        status(writer)
    stream = io.BytesIO()
    writer.write(stream)
    data = stream.getvalue()
    if kind == "STATE":
        for marker in [b"STATE WORKSHEET    /    ZZ", b"CALCULATION-METHOD-AND-SCOPE-MARKER-2026"]:
            check(data.count(marker) == 1, marker)
    check(all(flag not in data for flag in (b"/JavaScript", b"/XFA", b"/Launch", b"/OpenAction")), kind)
    offsets = []
    for line, (slot, _, _) in zip(MAP[kind], markers.values(), strict=True):
        value = f"/V ({slot})".encode()
        appearance = f"({slot}) Tj".encode()
        check(data.count(value) == data.count(appearance) == 1, (line, slot))
        offsets.append(f"{line} {data.index(value) + 4} {data.index(appearance) + 1}")
    return data, "\n".join(offsets)


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    target = Path(f"src/CSweet.TaxEngine.Forms/Forms/ReturnForms{YEAR}.bin")
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        for kind in [*PINS, "STATE"]:
            source = state_page() if kind == "STATE" else (Path(sys.argv[1]) / (PINS[kind][0] + ".pdf")).read_bytes()
            pdf, offsets = build(kind, source)
            for file, content in [(kind + ".pdf", pdf), (kind + ".map", offsets)]:
                archive.writestr(zipfile.ZipInfo(file), content, compress_type=zipfile.ZIP_DEFLATED)
    if "--check" in sys.argv:
        check(target.read_bytes() == buffer.getvalue(), "Rebuilt form kit differs from the reviewed release")
    else:
        target.write_bytes(buffer.getvalue())
    print(target, buffer.tell(), hashlib.sha256(buffer.getvalue()).hexdigest().upper())
