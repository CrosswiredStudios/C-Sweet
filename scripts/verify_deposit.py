"""Independent placement checks for synthetic private 2025 print downloads."""
import io
from pathlib import Path
import re
from zipfile import ZipFile

from pypdf import PdfReader

# Remaining refunds after the elections in the verified interview fixtures.
REFUNDS = {"wages25": (3054, 1356), "bank25": (7921, 1800), "estimates25": (2555, 1656),
           "ocr-workpay25": (2654, 190), "improvements25": (17, 0)}


def require(condition, reason):
    if not condition:
        raise AssertionError(reason)


def paint(page):
    res = page["/Resources"]["/XObject"]
    ink = {}
    for x, y, key in re.findall(rb"q 1 0 0 1 ([-.0-9]+) ([-.0-9]+) cm (/Entry\d+) Do Q", page.get_contents().get_data()):
        pos = float(x), float(y)
        require(pos not in ink, "Overlapping field")
        ink[pos] = res[key.decode()].get_data()
    return res["/Base"].get_data(), ink


def entry(stream):
    chars = re.findall(rb"<([0-9a-f]+)> Tj", stream)
    if chars:
        return bytes.fromhex(b"".join(chars).decode()).decode("ascii")
    require(b"0.13 w" in stream and b" l S Q" in stream, "Unrecognized checkbox")
    return True


def changed(page, original, baseline, values):
    base, printed = paint(page)
    require(base == original.get_contents().get_data(), "Different government artwork")
    if baseline is not None:
        for pos, ink in paint(baseline)[1].items():
            require(printed.pop(pos, None) == ink, "Changed reviewed field")
    expected = {}
    for i, value in values.items():
        widget = original["/Annots"][i].get_object()
        expected[tuple(round(float(n), 3) for n in widget["/Rect"][:2])] = value
    require({k: entry(v) for k, v in printed.items()} == expected, "Wrong deposit amount, account or placement")


def verify_originals(target, forms, split, copy, render, verify_filled, expected):
    """Check editable deposits against agency widget positions and the clean household package."""
    path = str(target) + (".split-filled" if split else ".one-filled")
    with ZipFile(path) as private, ZipFile(str(target)+".filled-personal") as plain:
        # Only the reviewed PDFs belong here. Compare the order to the already
        # verified clean set. Form 8888 has sequence number 56.
        federal, california = ([p.split("-", 1)[1] for p in plain.namelist() if p.startswith(folder+"/")]
                               for folder in ("Federal", "California"))
        if split:
            pos = next((i for i, doc in enumerate(federal) if doc.split("-")[0].split(".")[0]
                        in ("8959", "8960", "4562", "8582")), len(federal))
            federal.insert(pos, "8888.pdf")
        order = [(f"{folder}/{i:03}-"+doc, doc[:-4]) for folder, items in
                 [("Federal", federal), ("California", california)] for i, doc in enumerate(items, 1)]
        copies = [f"Federal-Copy/{i:03}-"+doc for i, doc in enumerate(federal, 1)] if copy else []
        require(private.namelist() == [path for path, _ in order]+copies+["START.txt"], "Private original order")
        for dest in copies:
            require(private.read(dest) == private.read(dest.replace("Federal-Copy/", "Federal/")), "Changed federal copy")
        notes = private.read("START.txt").decode()
        require("Contains bank details" in notes and ("Federal copy required." in notes) == copy, "Private directions")
        if split:
            require("8888.pdf · PDF pages 1" in notes and "8888.pdf · PDF pages 1," not in notes, "8888 instruction pages")
        for key in ("00Z-109", "00CA-908", "00AZ-423809001234", "000001234", "C-000123", "00Z-123456789ABCD"):
            require(key not in notes and all(key.encode().hex().encode() not in plain.read(p)
                                              for p in plain.namelist()), "Account in ordinary download")
        clean = {k.split("-", 1)[1][:-4]:k for k in plain.namelist() if k.endswith(".pdf")}
        for name, doc in order:
            raw = private.read(name)
            if doc != "8888":
                base = plain.read(clean[doc])
            else:
                base = (forms / "f8888.pdf").read_bytes()
            before = PdfReader(io.BytesIO(base), strict=True)
            after = PdfReader(io.BytesIO(raw), strict=True)
            prior = before.get_fields()
            changes = {}
            if doc in expected:
                source, page, values = expected[doc]
                positions = {widget.idnum:k for k, f in prior.items()
                             for widget in f.get("/Kids", [f.indirect_reference])}
                for i, wanted in values.items():
                    widget = before.pages[page]["/Annots"][i]
                    if wanted is True:
                        states = [s for s in widget.get_object()["/AP"]["/N"] if s != "/Off"]
                        require(len(states) == 1, "Ambiguous deposit checkbox")
                        wanted = states[0][1:]
                    changes[positions[widget.idnum]] = wanted
                verify_filled((forms / source).read_bytes(), raw, changes, doc, render)
            current = after.get_fields()
            require(prior.keys() == current.keys() and all(
                f.get("/V") == current[k].get("/V") for k, f in prior.items() if k not in changes),
                "Unexpected changes outside deposit fields on "+doc)


def verify(target, forms, sample, data, render, verify_filled):
    if sample not in REFUNDS:
        return
    fed, state = REFUNDS[sample]
    read = lambda path: PdfReader(path, strict=True)
    before = [read(str(target)+"."+region+".pdf") for region in ("US", "CA")]
    pages = len(before[0].pages)
    state_pages = len(before[1].pages) - (pages if sample not in ("wages25", "estimates25") else 0)
    us, ca, extra = [read(forms / (name+".pdf")) for name in ("f1040", "ca540", "f8888")]
    # Sequence 56 precedes the repeated 4562s and the passive loss form.
    index = pages - sum(3 for key in data["lines"] if key.startswith("4562-") or key == "8582")
    names = "Test A O'Neil" + (" & Other Example" if data["joint"] else "")
    for split in (False, True):
        with ZipFile(str(target)+(".split" if split else ".one")) as archive:
            paths = ["Federal/Federal-private-review.pdf", "California/CA-private-review.pdf"]
            require(archive.namelist() == paths, "Private file list")
            raw = [archive.read(k) for k in paths]
        one, two = [read(io.BytesIO(b)) for b in raw]
        copy = split or state_pages < len(before[1].pages)
        require(len(one.pages) == pages + int(split) and
                len(two.pages) == state_pages + (len(one.pages) if copy else 0), "Private packet size")
        for doc in (one, two):
            require(set(doc.root_object) == {"/Type", "/Pages", "/ViewerPreferences"} and
                    all("/Annots" not in p for p in doc.pages), "Unexpected active content")
        banks = {"1040": ("f1040.pdf", 1, {44: True} if split else {46: "010000003", 47: True, 49: "00Z-109"})}
        if split:
            banks["8888"] = ("f8888.pdf", 0, {
                0: "25", 1: names, 2: "123-45-6789", 3: "1", 4: "010000003", 5: True, 7: "00Z-109",
                8: "2", 9: "320000007", 11: True, 12: "00AZ-423809001234", 13: str(fed-3),
                14: "010000003", 15: True, 17: "000001234", 19: str(fed)})
        if state:
            banks["CA540"] = ("ca540.pdf", 4, {
                9: "1", 10: "010000003", 12: True, 13: "C-000123", 14: str(state-1),
                15: "320000007", 16: True, 18: "00Z-123456789ABCD"} if split else
                {9: str(state), 10: "320000007", 12: True, 13: "00CA-908"})
        verify_originals(target, forms, split, copy, render, verify_filled, banks)
        for i, page in enumerate(one.pages):
            if split and i == index:
                changed(page, extra.pages[0], None, banks["8888"][2])
            elif i == 1:
                changed(page, us.pages[1], before[0].pages[1], banks["1040"][2])
            else:
                require(paint(page) == paint(before[0].pages[i-int(split and i > index)]), "Different federal page")
            if copy:
                require(paint(page) == paint(two.pages[i+state_pages]), "Wrong federal copy for California")
        for i in range(state_pages):
            if i == 4 and state:
                changed(two.pages[i], ca.pages[i], before[1].pages[i], banks["CA540"][2])
            else:
                require(paint(two.pages[i]) == paint(before[1].pages[i]), "Different state page")
        if render:
            import pypdfium2 as pdfium
            from contextlib import closing
            for region, (b, wanted) in enumerate(zip(raw, ([1, index] if split else [1], [4]))):
                with pdfium.PdfDocument(b) as pdf:
                    for number in wanted:
                        with closing(pdf[number]) as page, closing(page.get_textpage()) as text:
                            printed = re.sub(r"\s+", "", text.get_text_range())
                            if region == 0:
                                require("00Z-109" in printed or (split and number == 1), "Federal account not readable")
                            elif state:
                                require(("C-000123" if split else "00CA-908") in printed, "CA account not readable")
    print(sample, "private single and split deposits verified in print and on editable originals", flush=True)
