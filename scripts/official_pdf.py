"""Compile incremental-update recipes only for hash-checked, reviewed agency PDFs.

No PDF parser or arbitrary input file is needed in the offline guide. Field
dictionaries retain original references, flags, formatting and page links.
"""
from base64 import b64encode
from io import BytesIO
import re
from xml.etree import ElementTree as ET

from pypdf import PdfReader
from pypdf.generic import DictionaryObject, NameObject


def require(valid, message):
    if not valid:
        raise ValueError(message)


def pdf_token(value):
    buf = BytesIO()
    value.write_to_stream(buf)
    return buf.getvalue()


def dictionary(obj, remove):
    # Byte-preserving prefix of a dictionary. The writer adds only the
    # value and/or appearance keys listed here, then the closing delimiter.
    copied = DictionaryObject({key: item for key, item in obj.items() if key not in remove})
    raw = pdf_token(copied)
    require(raw.endswith(b">>"), "Invalid PDF dictionary")
    return b64encode(raw[:-2]).decode("ascii")


def widget_plan(widget, parent, button):
    ref = widget.indirect_reference
    require(ref.generation == 0 and widget.get("/Subtype") == "/Widget" and
            widget.get("/F", 0) & 7 == 4 and "/Kids" not in widget, "Unexpected widget flags")
    x, y, right, top = map(float, widget["/Rect"])
    width, height = round(right - x, 3), round(top - y, 3)
    require(width > 0 and height > 0 and widget.get("/MK", {}).get("/R", 0) == 0, "Widget geometry")
    result = dict(id=ref.idnum, w=width, h=height,
                  prefix=dictionary(widget, {"/AP", "/AS", "/V"}))
    if not button:
        style = widget.get("/DA", parent.get("/DA", ""))
        font = re.search(r"([0-9.]+)\s+Tf", style)
        require(font and "Tf" in style, "Missing font")
        result.update(size=float(font[1]) or 10, align=int(widget.get("/Q", parent.get("/Q", 0))))
    return result


def field_plan(field, selected, pages):
    obj = field.indirect_reference.get_object()
    require(field.indirect_reference.generation == 0 and obj.get("/V") in (None, "", "/Off") and
            not obj.get("/Ff", 0) & 1, "Expected writable, blank field")
    result = dict(id=field.indirect_reference.idnum)
    widgets = [ref.get_object() for ref in obj.get("/Kids", [obj])]
    require(all(w.indirect_reference.idnum in pages for w in widgets), "Detached field")
    if "/Kids" in obj:
        result["parent"] = dictionary(obj, {"/V"})
    if selected:
        # A radio's external XFDF label may differ from its PDF appearance name.
        state = str(list(obj["/Opt"]).index(selected)) if "/Opt" in obj else selected
        key = NameObject("/" + state)
        require(all(w.get("/AS", "/Off") == "/Off" for w in widgets), "Preselected widget")
        widgets = [w for w in widgets if key in w["/AP"]["/N"]]
        require(len(widgets) == 1, "Ambiguous button appearance")
        result["state"] = pdf_token(key).decode("ascii")
    else:
        result.update(limit=int(obj.get("/MaxLen", 0)), multiline=bool(obj.get("/Ff", 0) & 4096),
                      comb=bool(obj.get("/Ff", 0) & 16777216))
        require(not result["comb"] or result["limit"], "Unbounded comb")
    result["widgets"] = [widget_plan(w, obj, bool(selected)) for w in widgets]
    return result


def dataset_plan(kind, packets, bindings, fields):
    # Reviewed hybrid forms bind each value to one unique XFA leaf.
    stream = packets[packets.index("datasets") + 1].get_object()
    raw = stream.get_data().decode("ascii")
    ET.fromstring(raw)
    require(stream.indirect_reference.generation == 0, "Unexpected XFA generation")
    slots = {}
    for label, (name, _) in bindings.items():
        leaf = re.fullmatch(r"([A-Za-z0-9_]+)\[\d+\]", name.split(".")[-1])[1]
        if kind in ("S1", "S1A", "S2", "S3", "A", "B") and label in ("names", "ssn"):
            # The name and SSN header fields explicitly have bind match="none".
            template = packets[packets.index("template") + 1].get_object().get_data()
            node = ET.fromstring(template).find(f".//{{*}}field[@name='{leaf}']")
            require(node.find("{*}bind").get("match") == "none", "Header binding changed")
            continue
        fields[label]["leaf"] = leaf
        if leaf not in slots:
            pattern = rf"<{leaf}\s*(?:/>|>[^<>]*</{leaf}\s*>)"
            match, = re.finditer(pattern, raw)
            slots[leaf] = list(match.span())
    return dict(id=stream.indirect_reference.idnum, raw=raw, slots=slots)


def member_marker(field, plan, name):
    # The FTB requires literal text in two numeric cells. Suppress exactly
    # these two number actions only in the incremental review update.
    obj = field.indirect_reference.get_object()
    require(obj.get("/T") == name and obj.get("/MaxLen") == 12 and "/Kids" not in obj and
            obj.get("/FT") == "/Tx" and set(obj["/AA"]) == {"/K", "/F"}, "Check FTB supplemental cell")
    for key, fn in (("/K", "Keystroke"), ("/F", "Format")):
        require(dict(obj["/AA"][key]) == {"/S": "/JavaScript",
                "/JS": f'AFNumber_{fn}(0, 0, 0, 0, "", true);'}, "Check FTB supplemental formatting")
    plan["widgets"][0]["prefix"] = dictionary(obj, {"/AP", "/AS", "/V", "/AA"})


def compile_plan(kind, raw, bindings):
    reader = PdfReader(BytesIO(raw), strict=True)
    trailer = reader.trailer
    require(not reader.is_encrypted and not reader.root_object["/AcroForm"].get("/NeedAppearances"),
            "Unsupported PDF")
    for key in ("/Root", "/Info"):
        require(trailer.raw_get(key).generation == 0, "Unexpected PDF generation")
    pages = {w.idnum for page in reader.pages for w in (page["/Annots"] if "/Annots" in page else [])}
    lookup = reader.get_fields()
    fields = {label: field_plan(lookup[name], value, pages) for label, (name, value) in bindings.items()}
    if kind == "CAK1":
        for key, number in (("20cFed", "3089"), ("20cCA", "3090")):
            name = "Sch K-1 (568) Form - " + number
            require(bindings[key] == [name, None],
                    "Check FTB supplemental binding")
            member_marker(lookup[name], fields[key], name)
    prev = int(re.search(rb"startxref\s+(\d+)\s+%%EOF\s*\Z", raw)[1])
    plan = dict(size=int(trailer["/Size"]), prev=prev, root=trailer.raw_get("/Root").idnum,
                info=trailer.raw_get("/Info").idnum, fileId=trailer["/ID"][0].original_bytes.hex(),
                fields=fields)
    for key, field in fields.items():
        if field.get("comb"):
            if kind == "CA3506" and key in ("7", "9"):
                require(field["limit"] == 2 and all(31 <= w["w"] <= 33 for w in field["widgets"]),
                        "Care percentage cells")
                continue
            if kind in ("1040", "8888") and re.fullmatch(r"(route|account)[123]", key):
                cells = 9 if key.startswith("route") else 17
                require(field["limit"] == cells and
                        all(abs(w["w"]-14.4*cells) < 0.1 for w in field["widgets"]), "Bank box geometry")
                continue
            require(kind == "1040" and key in ("ssn", "spouseSsn", "ssn0", "ssn1")
                    and field["limit"] == 9, "Unreviewed comb layout")
            # Tied to the pinned 2025 original, in points from the widget edge.
            field["dividers"] = [31.5, 53.25] if key in ("ssn", "spouseSsn") else [35.25, 59.5]
    packets = reader.root_object["/AcroForm"].get("/XFA")
    if packets:
        plan["xfa"] = dataset_plan(kind, packets, bindings, fields)
    return plan
