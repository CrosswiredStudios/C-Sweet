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


def verify(target, forms, sample, data, render):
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
        for i, page in enumerate(one.pages):
            if split and i == index:
                changed(page, extra.pages[0], None, {
                    0: "25", 1: names, 2: "123-45-6789", 3: "1", 4: "010000003", 5: True, 7: "00Z-109",
                    8: "2", 9: "320000007", 11: True, 12: "00AZ-423809001234", 13: str(fed-3),
                    14: "010000003", 15: True, 17: "000001234", 19: str(fed)})
            elif i == 1:
                changed(page, us.pages[1], before[0].pages[1],
                        {44: True} if split else {46: "010000003", 47: True, 49: "00Z-109"})
            else:
                require(paint(page) == paint(before[0].pages[i-int(split and i > index)]), "Different federal page")
            if copy:
                require(paint(page) == paint(two.pages[i+state_pages]), "Wrong federal copy for California")
        for i in range(state_pages):
            if i == 4 and state:
                changed(two.pages[i], ca.pages[i], before[1].pages[i],
                        {9: "1", 10: "010000003", 12: True, 13: "C-000123", 14: str(state-1),
                         15: "320000007", 16: True, 18: "00Z-123456789ABCD"} if split else
                        {9: str(state), 10: "320000007", 12: True, 13: "00CA-908"})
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
    print(sample, "private single and split deposits verified", flush=True)
