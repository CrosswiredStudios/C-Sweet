"""Bundle unmodified agency files and validated field names for the 2025 data transfer."""
import argparse
import hashlib
import io
import json
import logging
from pathlib import Path
import zipfile
from pypdf import PdfReader
from official_pdf import compile_plan
import return_form_layout
from print_assembly import PrintAssembly
from partnership_review import load_review, rows

ROOT = Path(__file__).resolve().parents[1]
PROFILE = json.loads((ROOT / "scripts/return-forms/2025.json").read_text(encoding="utf-8"))
OUT = ROOT / "src/CSweet.TaxEngine.Forms/Forms/OfficialTransfer2025.bin"


def checked(path, digest, text=False):
    raw = path.read_text(encoding="utf-8").encode() if text else path.read_bytes()
    if hashlib.sha256(raw).hexdigest().upper() != digest:
        raise ValueError(f"Unreviewed input {path.name}")
    return raw


def bindings(kind, raw, review):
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
        # A single-widget field can store its name on the parent (568 signer email).
        if ref.idnum not in names and "/Parent" in obj:
            parent = obj["/Parent"]
            children = parent.get("/Kids", [])
            if len(children) != 1 or children[0].idnum != ref.idnum:
                raise ValueError("Ambiguous field parent for " + label)
            ref = parent.indirect_reference
        register(label, names[ref.idnum], value)

    # Reuse the agency line mappings used to generate the review copy.
    for label, (page, number) in PROFILE["Fields"].get(kind, {}).items():
        if kind in ("CA540", "CA568", "CAK1"):
            prefix = {"CA540":"540_form_", "CA568":"Form 568 - ", "CAK1":"Sch K-1 (568) Form - "}[kind]
            register(label, prefix + str(number))
        else:
            tags = (f".f{page}_{number}[0]", f".f{page}_{number:02d}[0]")
            name, = [n for n in names.values() if n.endswith(tags)]
            register(label, name)

    if kind == "S1A":
        # Fields.S1A maps the shared calculation keys. Only these extra
        # source fields and the identity widgets are specific to the kit.
        for key, index in PROFILE["EmployeeDeductions"].items():
            widget(key, 1, index)
        if len({name for name, _ in result.values()}) != len(result):
            raise ValueError("Two Schedule 1-A entries use the same widget")
    elif kind == "B":
        layout = PROFILE["InterestSchedule"]
        for key, index in layout["fields"].items():
            widget(key, 1, index)
        for key, index in layout["no"].items():
            widget(key, 1, index, "2")
        for i in range(layout["rows"]):
            widget(f"payer{i}", 1, layout["firstName"] + layout["step"] * i)
            widget(f"amount{i}", 1, layout["firstAmount"] + layout["step"] * i)
    elif kind in PROFILE["PersonalDeductions"]:
        for key, number in PROFILE["PersonalDeductions"][kind].items():
            if kind == "A":
                widget(key, 1, number)
            elif key == "caOnly":
                register(key, f"540ca_form - {number} CB", "Yes")
            else:
                register(key, f"540ca_form - {number}")
    elif kind in ("SE", "S2", "S3", "8959", "8960"):
        widget("names", 1, 0)
        widget("ssn", 1, 1)
        if kind == "SE":
            widget("8a", 1, 14)
    elif kind == "4562":
        for label, index in {"names":0, "activity":1, "ssn":2, "17":24,
                             "19iDate":74, "19iBasis":75, "19i":79,
                             "19iSecondDate":80, "19iSecondBasis":81, "19iSecond":85}.items():
            widget(label, 1, index)
        for index, label in enumerate(("22", "23a", "23b"), 1):
            widget(label, 2, index)
    elif kind in ("8582", "CA3801"):
        ca = kind == "CA3801"
        for i, key in enumerate("names ssn 1a 1b 1c 1d 2a 2b 2c 2d 3 4 5 6 7 8 9 10 11".split()):
            widget(key, 1, i)
        # Parts IV–VIII. Both originals use the same columns. The state form
        # inserts the adjustment worksheets before the allocation tables.
        for part, page, first, columns, count, totals in [
                ("IV", 1, 19, "nabcde", 3, [49, 50, 51]),
                ("V", 2, 0, "nabcde", 4, [30, 31, 32]),
                ("VI", 2, 35, "nsabcd", 3, [65, None, 67, 68])]:
            if ca:
                first, totals = {"IV": (0, [30, 31, 32]), "V": (33, [63, 64, 65]),
                                 "VI": (66, [96, None, 98, 99])}[part]
                page = 3
            for row in range(count):
                for col, tag in enumerate(columns):
                    index = first + row * len(columns) + col
                    widget(f"{part}{row}{tag}", page, index)
            for col, index in enumerate(totals):
                if index is not None:
                    widget(f"{part}T{'abcd'[col]}", page, index)
        # Variable-length Parts VII and VIII use annual profile rows, including
        # the out-of-order third and fourth name widgets on California Side 3.
        for part, start in [("VII", 130 if ca else 94), ("VIII", 158 if ca else 122)]:
            for col, name in enumerate("abc"):
                if part == "VIII" or name != "b":
                    widget(part + "T" + name, 3 if ca else 2, start + col)
        if ca:
            for i in range(3):
                for j, col in enumerate("abcdef"):
                    widget(f"before{i}{col}", 2, i * 6 + j)
            for i in range(7):
                for j, col in enumerate("abcd"):
                    widget(f"after{i}{col}", 2, 73 + i * 4 + j)
            for i, col in enumerate("cde"):
                widget(f"afterT{col}", 2, 101 + i)
    elif kind == "1040":
        for i, label in enumerate(("first", "last", "ssn", "spouseFirst", "spouseLast", "spouseSsn",
                                   "street", "unit", "city", "state", "zip")):
            widget(label, 1, 17 + i)
        for label, index, value in [('home', 31, '1'), ('single', 34, '1'), ('joint', 35, '2'),
                                    ('noDigital', 44, '2')]:
            widget(label, 1, index, value)
        widget('35a', 2, 45)
        widget('36', 2, 50)
        widget('noDesignee', 2, 54, '2')
        widget('occupation', 2, 58)
        widget('spouseOccupation', 2, 60)
    elif kind == "8812":
        widget('names', 1, 0)
        widget('ssn', 1, 1)
        widget('12no', 1, 17, '1')
        widget('12yes', 1, 18, '2')
        widget('19yes', 2, 8, '2')
        widget('16bNo', 2, 11, '1')
    elif kind == "EIC":
        widget('names', 1, 0)
        widget('ssn', 1, 1)
    elif kind in ("S1", "E", "8995"):
        widget("names", 1, 0)
        widget("ssn", 1, 1)
        if kind == "E":
            for i, col in enumerate("ABC"):
                widget(col + "address", 1, 6+i)
                widget(col + "type", 1, 9+i)
            widget("1099yes", 1, 2, "1")
            widget("1099no", 1, 3, "2")
            widget("file1099yes", 1, 4, "1")
            widget("file1099no", 1, 5, "2")
            widget("otherLabel", 1, 70)
            widget("names2", 2, 0)
            widget("ssn2", 2, 1)
            widget("27no", 2, 3, "2")
            for i, row in enumerate("ABCD"):
                for j, key in [(4,"name"), (5,"kind"), (7,"ein")]:
                    widget("P"+row+key, 2, 6*i+j)
        if kind == "8995":
            for i in range(5):
                widget(f"name{i}", 1, 2+3*i)
                widget(f"ein{i}", 1, 3+3*i)
    elif kind == "B2":
        widget("name", 1, 0)
        widget("ein", 1, 1)
        # The supported 1065 roster is bounded at 32 individual members.
        # Page 1 holds 15. Part IV continues on page 2.
        for i in range(32):
            page, row = (1, i) if i < 15 else (2, i - 15)
            for col, key in enumerate(("partner", "ssn", "type")):
                widget(key + str(i), page, 2 + 3*row + col)
        widget("continuedName", 2, 0)
        widget("continuedEin", 2, 1)
        for line in range(1, 4):
            widget("total" + str(line), 1, 84 + line)
    elif kind == "B1":
        widget("name", 1, 0)
        widget("ein", 1, 1)
        # Part II has seven individual or estate rows.
        for i in range(7):
            for j, key in enumerate(("owner", "ssn", "country", "percent")):
                widget(key + str(i), 1, 37 + i*4 + j)
    elif kind == "1065":
        for key, index in dict(activity=10, product=11, code=12, started=14, assets=15).items():
            widget(key, 1, index)
        widget("cash", 1, 21, "1")
        widget("accrual", 1, 22, "2")
        widget("domesticLLC", 2, 2, "3")
        widget("noEntities", 2, 8, "2")
        widget("hasOwners", 2, 9, "1")
        widget("noOwners", 2, 10, "2")
        policy = review["partnerNotice"]
        widget("K16b", *policy["exception"], "1")
        if not result["K16b"][0].endswith("." + policy["widget"]):
            raise ValueError("Wrong exception checkbox on Schedule K")
        for question in rows(review, "scheduleB"):
            for target, selected in (("yes", "1"), ("no", "2"), ("count", None)):
                if target in question:
                    widget("scheduleB" + question["id"] + target.capitalize(), *question[target], selected)
        for i, key in enumerate(["first", "last", "street", "city", "state", "zip", "phone"], 14):
            widget("pr_" + key, 4, i)
        # Schedule B questions 16a and 16b.
        widget("1099yes", 3, 17, "1")
        widget("1099no", 3, 18, "2")
        widget("file1099yes", 3, 19, "1")
        widget("file1099no", 3, 20, "2")
        for key, index in dict(name=3, street=4, city=6, state=7, zip=9, ein=13, members=25).items():
            widget(key, 1, index)
        widget("analysis1", 6, 0)
        # LLC members are reported on the limited-partner row for this analysis.
        widget("analysisActive", 6, 8)
        widget("analysisPassive", 6, 9)
        widget("K19a", 5, 51)
        for line, index in [("1",14), ("14",86), ("16",94), ("19b",110), ("21",118), ("22",122)]:
            widget("L"+line+"b", 6, index)
            widget("L"+line+"d", 6, index+2)
        for key, index in dict(M1_1=125, M1_5=132, M1_8=139, M1_9=140, M2_1=141, M2_2a=142,
                               M2_3=144, M2_5=147, M2_6a=148, M2_8=153, M2_9=154).items():
            widget(key, 6, index)
        widget("K14a", 5, 28)
        widget("K14c", 5, 30)
    elif kind == "K1":
        widget("manager", 1, 13, "1")
        widget("otherMember", 1, 14, "2")
        widget("domestic", 1, 15, "1")
        widget("individual", 1, 20)
        widget("noBuiltIn", 1, 45, "2")
        for i, label in enumerate(("code19", "amount19", "code19Second", "amount19Second"), 96):
            widget(label, 1, i)
        widget("codeZ", 1, 100)
        widget("statement", 1, 101)
        for index, label in enumerate(("codeA", "14a", "codeC", "14c"), 75):
            widget(label, 1, index)
        for i in range(6):
            widget("J" + str(i), 1, 22 + i)
            widget("D" + str(i), 1, 30 + i)
        for key, index in dict(ein=7, company=8, ssn=11, member=12).items():
            widget(key, 1, index)
    elif kind == "CA568":
        # Form 568 exports Yes and No via differently ordered /Opt arrays.
        # Bind the printed choice, never assume index 0 means Yes.
        for question in rows(review, "form568"):
            if "radio" not in question:
                continue
            key = question["id"]
            name = f"Form 568 - {question['radio']} RB"
            options = fields[name].get("/Opt")
            for answer in (["No"] if question["action"] == "noOnly" else ["Yes", "No"]):
                selected = str(options.index(answer)) if options else answer
                register("ca" + key + answer, name, selected)
        for key, number in {"10":1035, "18":2003, "19":2004, "20":2005, "21":2006, "dba":3009, "lastReport":3018,
                            "remitDollars":3019, "remitCents":3020}.items():
            register(key, f"Form 568 - {number}")
        for line, number in [("1",6001), ("14",6045), ("16",6049), ("19b",6057), ("21",6061), ("22",6063)]:
            register("L"+line+"b", f"Form 568 - {number}")
            register("L"+line+"d", f"Form 568 - {number+1}")
        for key, number in dict(assets=1019, K19aFed=5107, K19aCA=5109, K21aFed=5121, K21aCA=5123,
                                K21active=5125, K21passive=5126, M1_1=6065, M1_5=6073, M1_8=6080,
                                M1_9=6081, M2_1=6082, M2_2a=6083, M2_3=6085, M2_5=6087, M2_6a=6088,
                                M2_8=6091, M2_9=6092).items():
            register(key, f"Form 568 - {number}")
        for key, number in dict(started=1018, code=2007, activity=2008, product=2009).items():
            register(key, f"Form 568 - {number}")
        register("cash", "Form 568 - 1015 RB", "0")
        register("accrual", "Form 568 - 1015 RB", "1")
        for key, number in dict(name=1003, sos=1004, ein=1006, street=1007, city=1009, state=1010,
                                zip=1011, members=2010, B1a=4017, B1b=4018, B1c=4019, B3=4021,
                                B12=4030, B13=4031, B14=4032, B15=4033, B16=4034, B18=4038, B19=4039,
                                B20=4040, B21=4041, B22=4042, B23=4043, K1d=5003,
                                IW1a=7001, IW7=7011, **{"8":1033, "14":1038}).items():
            register(key, f"Form 568 - {number}")
    elif kind == "CAK1":
        register("19bFed", "Sch K-1 (568) Form - 3075")
        register("19dCA", "Sch K-1 (568) Form - 3077")
        register("individual", "Sch K-1 (568) Form - 1016 RB", "See instructions. (1) Individual")
        register("domestic", "Sch K-1 (568) Form - 1027 RB", "1")
        register("resident", "Sch K-1 (568) Form - 2004 RB", "0")
        register("noBuiltIn", "Sch K-1 (568) Form - 2005 RB", "1")
        for i in range(6):
            widget("J" + str(i), 1, 30 + 2*i)
            widget("J" + str(i) + "fraction", 1, 31 + 2*i)
            widget("D" + str(i), 1, 44 + i)
            widget("L" + str(i+1), 2, 12 + i)
        for key, number in dict(member=1003, ssn=1004, address=1005, memberCity=1006, memberState=1007,
                                memberZip=1008, ein=1009, sos=1010, name=1011, street=1012, city=1013,
                                state=1014, zip=1015, **{"1d":2014}).items():
            register(key, f"Sch K-1 (568) Form - {number}")
    elif kind == "CA540":
        for key, number in dict(first=1003, middle=1004, last=1005, ssn=1007, spouseFirst=1008,
                                spouseMiddle=1009, spouseLast=1010, spouseSsn=1012, street=1015,
                                unit=1016, city=1018, state=1019, zip=1020, dob=1024, spouseDob=1025,
                                repeatName=2001, repeatSsn=2002).items():
            register(key, f"540_form_{number}")
        for key, number in {47:3005, 91:3019, 92:3022, 93:3023, 95:3025, 98:4003, 99:4004, 111:5002, 112:5003,
                            114:5006, 115:5007}.items():
            register(str(key), f"540_form_{number}")
        for key, number in dict(table=2026, rate=2027, coverage=3021).items():
            register(key, f"540_form_{number} CB", 'Yes')
        for key, number, value in [('noUseTax', 3020, '0'), ('noSharing', 5017, '1'), ('noDesignee', 6008, '1')]:
            register(key, f"540_form_{number} RB", value)
        for key, value in [('single','1'), ('joint','2')]:
            name = '540_form_1036 RB'
            state, = [v for v in fields[name]['/_States_'] if v.startswith('/' + value + ' .')]
            register(key, name, state[1:])
    for key, entry in PROFILE["MinimumTaxFields"].get(kind, {}).items():
        widget(key, *entry)
        if any(label != key and name == result[key][0] for label, (name, _) in result.items()):
            raise ValueError("Minimum tax field overlaps another line on " + kind)
    for key, entry in PROFILE["CareFields"].get(kind, {}).items():
        widget(key, *entry)
        if any(label != key and name == result[key][0] for label, (name, _) in result.items()):
            raise ValueError("Care field overlaps another line on " + kind)
    if kind == "CA3506":
        for i, (name, state) in enumerate(PROFILE["CareOrganizations"]):
            register("organization" + str(i), name, state)
            if not result["organization" + str(i)][1].startswith("Organization"):
                raise ValueError("Check provider type")
    for key, entry in PROFILE["DepositFields"].get(kind, {}).items():
        widget(key, *entry)
    for section in ("DependentFields", "SocialSecurityFields", "MemberReceiptFields", "ServicePaymentFields", "AnnualTaxFields", "PassiveAdjustmentFields", "PassiveAllocationFields"):
        if kind not in PROFILE[section]:
            continue
        # Two adjacent boxes often share the exact type and export value.
        # Cross-check against the printed columns independently of annotation order.
        expected = return_form_layout.load(PROFILE["Year"], section)[kind]
        addresses = {key: (p, i) for key, (p, i, *_) in PROFILE[section][kind].items()}
        widgets = {(p, i): (key, doc.pages[p - 1]["/Annots"][i].get_object())
                   for key, (p, i) in addresses.items()}
        return_form_layout.verify_boxes(kind, addresses, widgets, expected)
    for section in ("FilingFields", "DependentFields", "SocialSecurityFields", "MemberReceiptFields", "ServicePaymentFields", "AnnualTaxFields", "PassiveAdjustmentFields", "PassiveAllocationFields"):
        for key, entry in PROFILE[section].get(kind, {}).items():
            widget(key, *entry)
            if any(label != key and name == result[key][0] for label, (name, _) in result.items()):
                raise ValueError("Filing field overlaps another line on " + kind)
    for key, index in PROFILE["VoucherFields"].get(kind, {}).items():
        widget(key, 1, index)
    return result


def payments(profile, maps):
    procedures = profile["Payments"]
    if procedures["year"] != profile["Year"] or procedures["revision"] != 1:
        raise ValueError("Review payment workflow version")
    expected = {"personal": {"1040": ("1040V", "check"), "CA540": ("CA3582", "efile")},
                "business": {"CA568": ("CA3588", "efile")}}
    vouchers = set()
    for scope, targets in expected.items():
        routes = procedures[scope]
        if sorted(row["form"] for row in routes) != sorted(targets):
            raise ValueError("Review payment coverage")
        for row in routes:
            form = row["form"]
            links = [row["online"], row["instructions"]]
            if (row["voucher"], row["mail"]) != targets[form]:
                raise ValueError("Review payment route")
            kinds = [row["voucher"]]
            lines = [row[k] for k in ("tax", "paid", "over", "due")]
            if form == "CA568":
                annual = row["annual"]
                if annual["voucher"] != "CA3522":
                    raise ValueError("Review annual tax voucher")
                kinds.append(annual["voucher"])
                links.append(annual["instructions"])
                lines.extend([annual["line"], annual["fee"], row["charges"]])
            if form == "CA540":
                lines.extend(row["late"][k] for k in ("line", "credit", "remaining", "before", "refund"))
                epay = row["ePay"]
                if not 0 < epay["payment"] < epay["liability"]:
                    raise ValueError("Review electronic payment thresholds")
                links.append(epay["instructions"])
            origin = "https://www.irs.gov/" if form == "1040" else "https://www.ftb.ca.gov/"
            if (any(not url.startswith(origin) for url in links) or
                    len(set(lines)) != len(lines) or not set(lines) <= maps[form].keys()):
                raise ValueError("Review payment sources for " + form)
            for kind in kinds:
                fields = maps[kind]
                if (kind in vouchers or len({name for name, _ in fields.values()}) != len(fields)
                        or not {"amount", "street", "city", "state", "zip"} <= fields.keys()
                        or not (fields.keys() - {"amount", "phone"}) <= maps[form].keys()):
                    raise ValueError("Review voucher fields for " + kind)
                vouchers.add(kind)
    if vouchers != profile["VoucherFields"].keys():
        raise ValueError("Unrouted payment voucher")
    return procedures


def build(folder, agent):
    root = agent / "src/CSweet.Agent.Finance.TaxPrep"
    rules = json.loads((root / "Rules/2025.json").read_text(encoding="utf-8"))
    if rules["Bank"]["PayerRows"] != PROFILE["InterestSchedule"]["rows"]:
        raise ValueError("Different payer counts in Schedule B and annual rules")
    registry = {**PROFILE["Sources"], **PROFILE["Attachments"]}
    buf = io.BytesIO()
    maps = {}
    review, compiled = load_review(PROFILE)
    assembly = PrintAssembly(PROFILE)
    with zipfile.ZipFile(buf, 'w') as z:
        def add(name, data):
            z.writestr(zipfile.ZipInfo(name), data, compress_type=zipfile.ZIP_DEFLATED)
        for kind in ("1040", "CA540", "8812", "S1", "S1A", "E", "8995", "1065", "K1", "CA568", "CAK1", "SE", "S2", "S3", PROFILE["PersonalAssembly"]["surtaxes"]["medicare"],
                     PROFILE["PersonalAssembly"]["surtaxes"]["investment"], *PROFILE["Attachments"]):
            source, pin = registry[kind]
            raw = checked(folder / (source + ".pdf"), pin)
            maps[kind] = bindings(kind, raw, review)
            plan = compile_plan(kind, raw, maps[kind])
            assembly.add(kind, raw, plan)
            add(kind + ".plan.json", json.dumps(plan, sort_keys=True, separators=(',', ':')).encode())
            add(kind + ".pdf", raw)
        add("payments.json", json.dumps(payments(PROFILE, maps), sort_keys=True, separators=(',', ':')).encode())
        add("assembly.json", json.dumps(assembly.finish(), sort_keys=True, separators=(',', ':')).encode())
        add("partnership.json", json.dumps(compiled, sort_keys=True, separators=(',', ':')).encode())
        add("fields.json", json.dumps(maps, sort_keys=True, separators=(',', ':')).encode())
        for name, pin in [('FederalTable', rules['FederalTableSha256']),
                          ('CaliforniaTable', rules['California']['TableSha256']),
                          ('ResidentialTable', '6CC8A90A69BFA8A6ACE3F33880B5A409EFF9414EC8DB2E24FFD14BBF9D7074F5'),
                          ('EarnedCredit', rules['EarnedCredit']['TableSha256'])]:
            add(name + '.csv', checked(root / (name + "2025.csv"), pin, True))
        # Use the same reviewed annual data to independently check returns above the printed tables.
        def bands(status, index):
            ca = rules["Resident"]["CA"]["Joint" if index else "Default"]
            return {"FederalEdges":rules["Federal"][status]["Edges"], "FederalRates":rules["Rates"],
                    "StateEdges":ca["Edges"], "StateRates":ca["Rates"], "StateFixed":rules["California"]["FixedTax"][index]}
        add("bands.json", json.dumps([bands("single",0), bands("joint",1)]).encode())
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
