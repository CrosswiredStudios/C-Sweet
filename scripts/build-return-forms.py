"""Build the browser review kit offline from 2026 IRS AcroForms.

Use Python 3.13, pypdf 6.21.4 and reportlab 4.4.9 from the repo root.
python scripts/build-return-forms.py path/to/public-pdfs
Each source is https://www.irs.gov/pub/irs-pdf/<name>.pdf. Never provide returns.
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

PINS = {
    "1040": ("f1040", "B9C7D6F6027374FDD5DC4688BD9C8B1098084FABE719910AA2607C8E897EE2EF"),
    "S1": ("f1040s1", "975A0829BF951D2FD8E9120A7E24B795EED4D7651B0FD5969CCA2C7188CB62C7"),
    "S2": ("f1040s2", "F77ECDF5D4CD5096E544E4F93C3263BBB0BD444F4DC20B08C627B6D01190AE88"),
    "E": ("f1040se", "E42733CB9E7E8DE228A0D8D98A0194600D62D344DB5E41C77FE3F8B66E64DAFA"),
    "SE": ("f1040sse", "A42F5A19C0E84A966A49B5F4CA021D3F49C4FDA2E087DA0B00BF2003525F8655"),
    "8812": ("f1040s8", "05B96BD809B37CFD0C223AC0909D2D82645EB8BFD6244701189F40AB8A4AB45C"),
    "1065": ("f1065", "8CDECDA303779FCB1FBA87596B8D91BEF3D875661F114E8D3CE41BABECAC59E6"),
    "K1": ("f1065sk1", "A58D19AC9F6833957A1B76BF405578A6B72BED6F9F4F8542ECE1CF2ED4DA56B5"),
}


def lines(keys, page, numbers):
    return {key: (page, n) for key, n in zip(keys.split(), numbers, strict=True)}


MAP = {
    "1040": lines("1a 1z 2b 8 9 10 11a", 1, [47, 57, 59, 72, 73, 74, 75])
            | lines("11b 12e 12f 13a 14 15 16 18 19 21 22 23 24a 24c 25a 25b 25c 25d 26 28 33 34 37", 2,
                    [1, 2, 3, 4, 6, 7, 9, 11, 12, 14, 15, 16, 17, 19, 20, 21, 22, 23, 24, 27, 34, 35, 40]),
    "S1": lines("3 5 10", 1, [7, 9, 38]) | lines("15 26", 2, [5, 30]),
    "S2": lines("4", 1, [15]) | lines("15 21", 2, [7, 20]),
    "SE": lines("2 3 4a 4c 6 8d 9 10 11 12 13", 1, [5, 6, 7, 9, 12, 17, 18, 19, 20, 21, 22]),
    "E": lines("23a 23c 23d 23e", 1, [95, 97, 98, 99]) | lines("24 25 26 32", 2, [3, 4, 5, 50])
         | lines("41", 3, [4]),
    "8812": lines("1 2d 3 4 5 6 7 8 9 10 11 12 13 14", 1, [3, *range(7, 20)])
            | lines("16a count 16b 17 18a 19 20 21 22 23 24 25 26 27", 2, [*range(2, 7), *range(8, 17)]),
    "1065": lines("1a 1b 1c 2 3 7 8 9 10 11 12 13 14 15 16c 17 18 19 20 21 22 23", 1,
                  [*range(19, 24), *range(27, 36), *range(38, 46)])
            | lines("K1 K4a K4b K4c", 5, [1, 6, 7, 8]),
    "K1": lines("1 4a 4b 4c L1 L2 L3 L4 L5 L6", 1, [34, 37, 38, 39, *range(26, 32)]),
}
for index, column in enumerate("ABC"):
    MAP["E"].update(lines(f"{column}days {column}use", 1, [21 + index * 2, 22 + index * 2]))
    for row, (_, number) in lines("3 5 6 7 8 9 10 11 12 13a 13b 14 15 16 17 18 19 20 21 22", 1,
                                  [28, *range(34, 56, 3), *range(61, 80, 3), 83, 86, 89, 92]).items():
        MAP["E"][column + row] = (1, number + index)


def check(condition, description):
    if not condition:
        raise ValueError(description)


def widgets(document, kind):
    ids = {field.indirect_reference.idnum: key for key, field in document.get_fields().items()}
    result = {}
    for page_no, page in enumerate(document.pages, 1):
        for ref in page["/Annots"]:
            obj = ref.get_object()
            name = ids[ref.idnum]
            check(obj["/Subtype"] == "/Widget" and name.endswith("." + obj["/T"])
                  and ref in obj["/Parent"]["/Kids"], name)
            tag = obj["/T"].split("[")[0]
            if tag.startswith(f"f{page_no}_") and tag.split("_")[1].isdigit():
                key = page_no, int(tag.split("_")[1])
                if key in MAP[kind].values():
                    check(key not in result and obj["/FT"] == "/Tx", name)
                    result[key] = name, obj
    check(len(result) == len(MAP[kind]), (kind, MAP[kind].values(), result.keys()))
    return result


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


def build(kind, source):
    check(hashlib.sha256(source).hexdigest().upper() == PINS[kind][1], f"Unreviewed edition of {kind}")
    reader = PdfReader(io.BytesIO(source))
    widgets(reader, kind)
    for key in ("/Names", "/Perms", "/OpenAction"):
        reader.root_object.pop(key, None)
    reader.root_object["/AcroForm"].pop("/XFA", None)
    writer = PdfWriter()
    writer.clone_document_from_reader(reader)
    writer.add_metadata({"/Title": f"2026 {kind} - Incomplete review - DO NOT FILE"})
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
        check(not obj.get("/V") and obj.get("/Q") in (1, 2), name)
        obj[N("/Q")] = NumberObject(2)
        markers[name] = (f"CS26{i:09}", "/DraftMono", 8)
    writer.update_page_form_field_values(None, markers, auto_regenerate=False)
    if kind == "1040":
        status(writer)
    stream = io.BytesIO()
    writer.write(stream)
    data = stream.getvalue()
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
    target = Path("src/CSweet.UI/Components/Finance/Forms/ReturnForms2026.bin")
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        for kind, (name, _) in PINS.items():
            pdf, offsets = build(kind, (Path(sys.argv[1]) / (name + ".pdf")).read_bytes())
            for file, content in [(kind + ".pdf", pdf), (kind + ".map", offsets)]:
                archive.writestr(zipfile.ZipInfo(file), content, compress_type=zipfile.ZIP_DEFLATED)
    target.write_bytes(buffer.getvalue())
    print(target, buffer.tell(), hashlib.sha256(buffer.getvalue()).hexdigest().upper())
