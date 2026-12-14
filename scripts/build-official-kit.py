"""Bundle unmodified agency files and validated field names for the 2025 data transfer."""
import argparse
import hashlib
import io
import json
import logging
from pathlib import Path
import zipfile
from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[1]
PROFILE = json.loads((ROOT / "scripts/return-forms/2025.json").read_text(encoding="utf-8"))
OUT = ROOT / "src/CSweet.UI/Components/Finance/Forms/OfficialTransfer2025.bin"


def checked(path, digest, text=False):
    raw = path.read_text(encoding="utf-8").encode() if text else path.read_bytes()
    if hashlib.sha256(raw).hexdigest().upper() != digest:
        raise ValueError(f"Unreviewed input {path.name}")
    return raw


def bindings(kind, raw):
    doc = PdfReader(io.BytesIO(raw), strict=True)
    fields = doc.get_fields()
    names = {v.indirect_reference.idnum: k for k, v in fields.items()}
    result = {}

    def register(label, name, selected=None):
        field = fields[name]
        if label in result or field['/FT'] != ('/Btn' if selected else '/Tx'):
            raise ValueError((kind, label, name))
        if selected and '/' + selected not in field['/_States_']:
            raise ValueError((name, selected))
        # An indexed radio appearance (/0, /1) may carry a distinct export value.
        # XFDF uses the option string. The PDF viewer resolves it to /AS.
        if selected and "/Opt" in field:
            selected = str(field["/Opt"][int(selected)])
        result[label] = [name, selected]

    def widget(label, page, index, value=None):
        ref = doc.pages[page - 1]['/Annots'][index]
        obj = ref.get_object()
        if obj['/Subtype'] != '/Widget':
            raise ValueError(label)
        register(label, names[ref.idnum], value)

    # Reuse the agency line mappings used to generate the review copy.
    for label, (page, number) in PROFILE["Fields"].get(kind, {}).items():
        if kind == "CA540":
            register(label, f"540_form_{number}")
        else:
            tag = f"f{page}_{str(number).zfill(2) if kind == '1040' else number}[0]"
            name, = [n for n in names.values() if n.endswith('.' + tag)]
            register(label, name)

    if kind == "1040":
        for i, label in enumerate(("first", "last", "ssn", "spouseFirst", "spouseLast", "spouseSsn",
                                   "street", "unit", "city", "state", "zip")):
            widget(label, 1, 17 + i)
        for label, index, value in [('home', 31, '1'), ('single', 34, '1'), ('joint', 35, '2'),
                                    ('noDigital', 44, '2')]:
            widget(label, 1, index, value)
        for i in range(2):
            for j, key in enumerate(("first", "last", "ssn", "relation")):
                widget(f"{key}{i}", 1, 46 + 4*j + i)
            for key, index in [('resident', 62), ('us', 63), ('ctc', 78)]:
                widget(f"{key}{i}", 1, index + i*2, '1')
        widget('35a', 2, 45)
        widget('noDesignee', 2, 54, '2')
        widget('occupation', 2, 58)
        widget('spouseOccupation', 2, 60)
    elif kind == "8812":
        widget('names', 1, 0)
        widget('ssn', 1, 1)
        widget('12yes', 1, 18, '2')
        widget('19yes', 2, 8, '2')
        widget('16bNo', 2, 11, '1')
    elif kind == "EIC":
        widget('names', 1, 0)
        widget('ssn', 1, 1)
        for i in range(2):
            for key, index in [('name', 2), ('ssn', 5), ('relation', 32), ('months', 35)]:
                widget(f"{key}{i}", 1, index + i)
            for j in range(4):
                widget(f"birth{i}{j}", 1, 8 + i*4 + j)
    elif kind == "CA540":
        for key, number in dict(first=1003, middle=1004, last=1005, ssn=1007, spouseFirst=1008,
                                spouseMiddle=1009, spouseLast=1010, spouseSsn=1012, street=1015,
                                unit=1016, city=1018, state=1019, zip=1020, dob=1024, spouseDob=1025,
                                county=1028, repeatName=2001, repeatSsn=2002).items():
            register(key, f"540_form_{number}")
        for i in range(2):
            for j, key in enumerate(("first", "last", "ssn", "relation")):
                register(f"{key}{i}", f"540_form_{2003 + 4*i + j}")
        for key, number in {47:3005, 91:3019, 92:3022, 93:3023, 95:3025, 99:4004, 111:5002,
                            114:5006, 115:5007}.items():
            register(str(key), f"540_form_{number}")
        for key, number in dict(same=1029, table=2026, coverage=3021).items():
            register(key, f"540_form_{number} CB", 'Yes')
        for key, number, value in [('noUseTax', 3020, '0'), ('noSharing', 5017, '1'), ('noDesignee', 6008, '1')]:
            register(key, f"540_form_{number} RB", value)
        for key, value in [('single','1'), ('joint','2')]:
            name = '540_form_1036 RB'
            state, = [v for v in fields[name]['/_States_'] if v.startswith('/' + value + ' .')]
            register(key, name, state[1:])
    return result


def build(folder, agent):
    root = agent / "src/CSweet.Agent.Finance.TaxPrep"
    rules = json.loads((root / "Rules/2025.json").read_text(encoding="utf-8"))
    registry = {**PROFILE["Sources"], **PROFILE["Attachments"]}
    buf = io.BytesIO()
    maps = {}
    with zipfile.ZipFile(buf, 'w') as z:
        def add(name, data):
            z.writestr(zipfile.ZipInfo(name), data, compress_type=zipfile.ZIP_DEFLATED)
        for kind in ("1040", "CA540", "8812", "EIC"):
            source, pin = registry[kind]
            raw = checked(folder / (source + ".pdf"), pin)
            maps[kind] = bindings(kind, raw)
            add(kind + ".pdf", raw)
        add("fields.json", json.dumps(maps, sort_keys=True, separators=(',', ':')).encode())
        for name, pin in [('FederalTable', rules['FederalTableSha256']),
                          ('CaliforniaTable', rules['California']['TableSha256']),
                          ('EarnedCredit', rules['EarnedCredit']['TableSha256'])]:
            add(name + '.csv', checked(root / (name + "2025.csv"), pin, True))
        add("cutoffs.json", json.dumps([rules["EarnedCredit"][s] for s in ("Single", "Joint")]).encode())
    return buf.getvalue()


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("forms", type=Path)
    args.add_argument("agent", type=Path)
    args.add_argument("--check", action="store_true")
    opts = args.parse_args()
    data = build(opts.forms, opts.agent)
    if opts.check:
        if OUT.read_bytes() != data:
            raise SystemExit("Original document kit differs from the reviewed build.")
    else:
        OUT.write_bytes(data)
    print(OUT.name, len(data), hashlib.sha256(data).hexdigest().upper())
