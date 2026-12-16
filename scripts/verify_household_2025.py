"""Independent 2025 six-return benchmark. Read PDF values, never TaxPrep lines or field maps.

Use with the linked household and operating LLC scenarios for this edition. All facts below are synthetic.
The exercise assumes current-year payments, two eligible children, no other
items and an explicit count of qualifying rentals in addition to the two LLCs.
References and what requires separate review are in finance-annual-rules.md.
"""
from decimal import Decimal as D, ROUND_HALF_UP
import hashlib
import io
import json
from string import Template
from pathlib import Path
import re
import zipfile

from pypdf import PdfReader

from partnership_reference_2025 import check_statements


def dollars(amount):
    return int(D(amount).quantize(D(1), rounding=ROUND_HALF_UP))


def expectation(allocated=False, rental_count=0, ordinary=False, *, withholding=(16500, 1800)):
    # North and South are two independent cash businesses. No inventory.
    # In the allocated case the first member is the same adult in both LLCs.
    result = {}
    carry = []
    for side, rent, guaranteed in (("north", 6000, 3000), ("south", 7000, 2000)):
        if ordinary:
            rent, guaranteed = 9000, 0
        sales, licenses, annual = 30000, 200, 800
        federal = sales - rent - guaranteed - licenses - annual
        california = sales - rent - guaranteed - licenses
        opening, contributed, withdrawn, debt = 10000, 2000, 6000, 800
        ending = opening + contributed + federal - withdrawn
        assets = ending + debt
        us, ca = {}, {}
        result[side] = entity = {"1065": us, "CA568": ca}
        # 1065 page 1, Schedule K, analysis of income and M-1/M-2.
        us.update(f1_16=assets, f1_18=2, f1_19=sales, f1_30=guaranteed, f1_33=rent,
                  f1_34=licenses + annual, f1_44=sales-federal, f1_45=federal,
                  f5_01=federal, f5_06=guaranteed, f5_08=guaranteed,
                  f5_29=federal+guaranteed, f5_31=sales, f5_50=withdrawn+1000-debt,
                  f6_01=federal+guaranteed, f6_89=assets, f6_121=ending, f6_125=assets,
                  f6_141=federal+guaranteed, f6_145=federal+guaranteed,
                  f6_149=withdrawn, f6_153=guaranteed or None, f6_155=ending)
        # 568 sides 1–2, B, K, L, M-1, M-2 and IW. The 3522 credit is a
        # separate fact from the tax included in the federal deductions.
        ca.update({1019: assets, 1027: sales, 1028: 0, 1029: annual, 1032: annual,
                   1033: 800, 1036: 800, 1040: 0, 1041: 0, 2010: 2,
                   4017: sales, 4032: guaranteed, 4041: rent+licenses, 4042: sales-california,
                   4043: california, 5001: federal, 5002: annual, 5003: california,
                   5024: guaranteed or None, 5106: annual, 5109: withdrawn+1000-debt,
                   5121: federal+guaranteed, 5123: california+guaranteed,
                   6046: assets, 6062: ending, 6064: assets, 6070: annual,
                   6081: california+guaranteed, 6092: ending, 7001: sales, 7025: sales})
        for i, share in enumerate([D("0.60"), D("0.40")], start=1):
            income = dollars(federal * share)
            payment = guaranteed if i == 1 else 0
            addition = dollars(annual * share)
            net = income + payment
            capital = dollars(ending * share)
            entity[f"K1-{i:02}"] = dict(f1_28=income, f1_31=capital, f1_32=0, f1_33=0, f1_34=income,
                                         Line20="Z*", f1_92="STMT", f1_93="AJ*", f1_94="STMT",
                                         f1_37=payment, f1_39=payment, f1_60=net, f1_62=([21000, 9000][i-1] if allocated and side == "south" else dollars(sales*share)))
            entity[f"CAK1-{i:02}"] = {"2006A": 0, "2006B": 0, 2009: income, 2011: capital, 2012: income, 2013: addition,
                                       2014: dollars(california * share), 2034: payment or None, 3073: addition,
                                       3077: dollars((withdrawn+1000-debt)*share)}
            if i == 1:
                carry.append((income, net, addition))

    result["home"] = home = {}
    wages = 120000
    withheld, ca_withheld = withholding
    properties, deductions, se_tax, adjustments, businesses, qbi = 0, 0, 0, 0, 0, []
    schedule = home["E"] = {}
    for i, (letter, adult, ss_wages) in enumerate([("A", "primary", wages), ("B", "spouse", 0)]):
        # Actual months under the residential mid-month convention. Both
        # buildings entered service in July. Land is excluded from basis.
        basis, month, receipts = 330000, 7, 24000
        depreciation = dollars(D(basis) / (D("27.5") * 12) * (D("12.5") - month))
        costs = 3000 + 1000 + 1200 + 200 + 600 + depreciation
        home["4562-"+letter] = dict(f1_75=basis, f1_79=depreciation, f2_2=depreciation)
        schedule.update({f"f1_{field+i}": value for field, value in
                         [(16, receipts), (61, depreciation), (68, costs), (71, receipts-costs)]})
        properties += receipts - costs
        income, net, ca_difference = carry[i]
        businesses += net
        adjustments += ca_difference
        schedule[f"f2_{19+5*i}"] = net
        if allocated:
            if i == 0:
                continue
            adult, ss_wages, net = "primary", wages, businesses
        earnings = dollars(net*D(".9235"))
        social = dollars(min(176100-ss_wages, earnings)*D(".124"))
        medicare = dollars(earnings*D(".029"))
        half = dollars(D(social + medicare)/2)
        home["SE-"+adult] = dict(f1_5=net, f1_7=earnings, f1_14=ss_wages,
                                  f1_19=social, f1_20=medicare, f1_21=social+medicare, f1_22=half)
        deductions += half
        se_tax += social + medicare
        if allocated:
            # One Schedule SE. Use the verified gross shares of the two
            # activities, independently of the product allocation routine.
            first = dollars(D(half)*18000/(18000+21000))
            qbi.extend([carry[0][0]-first, carry[1][0]-(half-first)])
        else:
            qbi.append(income-half)
    # These scenarios differ only in the reviewed eligibility choices. The two
    # rental figures already enter Schedule E and must not enter AGI again.
    if rental_count:
        for i in range(2-rental_count, 2):
            qbi.append(schedule[f"f1_{71+i}"])
    extra = properties + businesses
    schedule.update(f1_84=properties, f2_47=businesses, f2_78=extra)
    home["S1"] = dict(f1_09=extra, f1_38=extra, f2_05=deductions, f2_30=deductions)
    home["S2"] = dict(f1_15=se_tax, f2_24=se_tax)
    agi = wages + extra - deductions
    standard = 31500
    benefit = dollars(min(sum(qbi), agi-standard)*D(".20"))
    home["8995"] = dict(f1_05=qbi[0], f1_08=qbi[1], f1_18=sum(qbi), f1_27=agi-standard, f1_31=benefit)
    for i in range(rental_count):
        home["8995"][f"f1_{11+3*i}"] = qbi[i+2]
    taxable = agi - standard - benefit
    ca_agi = agi + adjustments
    ca_taxable = ca_agi - 11412
    if not (100000 <= taxable <= 206700 and 145448 < ca_taxable <= 742958 and agi <= 400000):
        raise ValueError("Recheck the 2025 benchmark worksheet bands")
    # Use the IRS tax computation worksheet, section B, instead of the
    # progressive brackets used by the product. FTB rate schedule Y below.
    regular = dollars(taxable * D(".22") - 10172)
    credit = min(2 * 2200, regular)
    total = regular - credit + se_tax
    home["8812"] = dict(f1_3=agi, f1_9=2, f1_10=credit, f1_18=regular, f1_19=credit)
    home["1040"] = dict(f1_47=wages, f1_72=extra, f1_73=wages+extra, f1_74=deductions,
                        f1_75=agi, f2_01=agi, f2_02=standard, f2_03=benefit, f2_06=taxable,
                        f2_08=regular, f2_11=credit, f2_15=se_tax, f2_16=total, f2_17=withheld,
                        f2_29=withheld, f2_35=total-withheld)
    ca_regular = dollars(D("6403.94") + D(".093") * (ca_taxable - 145448))
    exemptions = 2 * 153 + 2 * 475
    ca_total = ca_regular - exemptions
    home["CAAdj"] = {1002: wages, 1062: extra, 1064: adjustments, 3019: deductions,
                     4032: agi, 4034: adjustments}
    home["CA540"] = {1041: 2, 1042: 306, 2015: 2, 2016: 950, 2017: exemptions,
                     2019: agi, 2022: adjustments, 2023: ca_agi, 2024: 11412, 2025: ca_taxable,
                     2030: ca_regular, 3010: ca_total, 3011: ca_withheld, 5006: ca_total-ca_withheld}
    return result



def filing_entries(result, allocated):
    """Complete the independent fixture from the fictional ledgers, IDs and answers.

    Keys here identify the published fields, including radio indices. No field
    list is derived from a kit. Compare every populated field in both directions.
    """
    primary, spouse = "Test A O'Neil", "Other Example"
    ssn, spouse_ssn = "123-45-6789", "234-56-7890"
    street, city, zip_code = "77 Example <A>", "Sacramento", "95814"
    office, town, postal = "22 Example St", "Fresno", "93701"
    names = primary + " & " + spouse
    home = result["home"]
    main = home["1040"]
    # Joint, US home, no digital assets, two children eligible for CTC,
    # no designee, W-2 withholding only and no refundable credits.
    main.update(f1_14="Test A", f1_15="O'Neil", f1_16=ssn.replace("-", ""), f1_17="Other",
                f1_18="Example", f1_19=spouse_ssn.replace("-", ""), f1_20=street,
                f1_22=city, f1_23="CA", f1_24=zip_code, f2_40="Writing & Editing", f2_42="Clerk",
                f1_31="Test", f1_32="Test", f1_35="Child", f1_36="Child", f1_39="345678901",
                f1_40="456789012", f1_43="Child", f1_44="Child",
                f1_57=main["f1_47"], f2_05=main["f2_02"]+main["f2_03"], f2_10=main["f2_08"],
                f2_13=main["f2_11"], f2_14=main["f2_08"]-main["f2_11"], f2_20=main["f2_17"],
                f2_23=0, f2_24=0, f2_28=0)
    main.update({f"c1_{i}": "/1" for i in (5, 12, 13, 14, 15, 20, 23, 28, 29)})
    main.update({"c1_8[1]": "/2", "c1_10[1]": "/2", "c2_17[1]": "/2"})
    for form in ("S1", "S2", "8995"):
        home[form].update(f1_01=names, f1_02=ssn)
    ctc = home["8812"]
    ctc.update(f1_1=names, f1_2=ssn, f1_7=0, f1_8=ctc["f1_3"], f1_11=0, f1_12=0,
               f1_13=ctc["f1_10"], f1_14=400000, f1_15=0, f1_16=0, f1_17=ctc["f1_10"])
    ctc["c1_1[1]"] = "/2"
    qbi = home["8995"]
    qbi.update(f1_19=0, f1_20=qbi["f1_18"], f1_21=dollars(qbi["f1_18"]*D(".20")),
               f1_22=0, f1_23=0, f1_24=0, f1_25=0, f1_26=qbi["f1_31"], f1_28=0,
               f1_29=qbi["f1_27"], f1_30=dollars(qbi["f1_27"]*D(".20")), f1_32=0, f1_33=0)
    e = home["E"]
    e.update({"c1_1[1]": "/2", "c2_1[1]": "/2"})
    e.update(f1_1=names, f1_2=ssn, f1_77=48000, f1_79=6000,
             f1_80=home["4562-A"]["f2_2"]+home["4562-B"]["f2_2"],
             f1_81=48000-e["f1_84"], f1_82=e["f1_84"], f1_83=0,
             f2_36=0, f2_39=e["f2_47"], f2_40=0, f2_42=0, f2_45=e["f2_47"], f2_46=0)
    for i, letter in enumerate("AB"):
        home["4562-"+letter].update(f1_1=names, f1_2="Schedule E rental "+letter,
                                   f1_3=ssn, f1_74="07/2025", f2_3=0, f2_4=0)
        e.update({f"f1_{j+i}": v for j, v in [(3, f"{i+1} Test St, Fresno, CA 93701"), (6, i+1),
                  (34, 600), (43, 3000), (46, 0), (49, 1000), (55, 1200), (58, 200)]})
        e[f"f1_{9+i*2}"], e[f"f1_{10+i*2}"] = 180, 0
        for column in (15, 16, 17):
            e[f"f2_{column+5*i}"] = 0
        se = home.get("SE-"+("spouse" if i else "primary"))
        if se:
            se.update(f1_1=spouse if i else primary, f1_2=spouse_ssn if i else ssn, f1_6=se["f1_5"],
                      f1_9=se["f1_7"], f1_12=se["f1_7"], f1_17=se["f1_14"], f1_18=176100-se["f1_14"])

    ca = home["CA540"]
    ca.update({1003: "Test", 1004: "A", 1005: "O'Neil", 1007: ssn, 1008: "Other", 1010: "Example",
               1012: spouse_ssn, 1015: street, 1018: city, 1019: "CA", 1020: zip_code, 1024: "03/16/1985",
               1025: "08/23/1986", 1028: city, "1029 CB": "/Yes",
               "1036 RB": "/2 . Married/R D P filing jointly (even if only one spouse / R D P had income). See instructions.",
               2001: primary, 2002: ssn, 2003: "Test", 2004: "Child", 2005: "345-67-8901", 2006: "Child",
               2007: "Test", 2008: "Child", 2009: "456-78-9012", 2010: "Child", 2018: main["f1_47"],
               2021: ca[2019], "2027 CB": "/Yes", 2031: ca[2017], 2032: ca[3010], 2036: ca[3010],
               3005: 0, 3006: ca[3010], 3018: ca[3011], 3019: 0, "3020 RB": "/0", "3021 CB": "/Yes",
               3022: 0, 3023: ca[3011], 3025: ca[3011], 4005: ca[5006], 5002: ca[5006],
               "5017 RB": "/1", "6008 RB": "/1"})
    home["CAAdj"].update({1000: names, 1001: ssn, 1027: main["f1_47"], 3007: main["f1_73"],
                          3009: ca[2022], 4029: main["f1_74"]})

    for n, side in enumerate(("north", "south")):
        firm, ein, sos = f"Example LLC {n+1}", f"12-345678{n}", f"20250000123{n}"
        owner, tax_id = (spouse, spouse_ssn) if n and not allocated else (primary, ssn)
        e.update({f"f2_{3+n*3}": firm, f"f2_{4+n*3}": "P", f"f2_{5+n*3}": ein})
        qbi.update({f"f1_0{3+n*3}": firm, f"f1_0{4+n*3}": ein})
        entity = result[side]
        us, state = entity["1065"], entity["CA568"]
        service = us["f1_30"]
        entity["B1"] = dict(f1_1=firm, f1_2=ein, f1_38=owner, f1_39=tax_id, f1_40="United States", f1_41=60)
        us.update(f1_04=firm, f1_05=office, f1_07=town, f1_08="CA", f1_10=postal, f1_11="Janitorial",
                  f1_12="Office cleaning", f1_13="561720", f1_14=ein, f1_15="04/07/2021", c1_6="/1",
                  f1_21=30000, f1_23=30000, f1_28=30000, f3_6=0, f3_7=0, f3_8=0, f3_11=0,
                  f4_04="Sam", f4_05="Lake", f4_06=office, f4_07=town, f4_08="CA", f4_09=postal,
                  f4_10="5595550100", f5_07=0, c5_2="/1")
        us.update({f"f1_{j}": 0 for j in (20,22,27,29,31,32,35,38,39,40,41,42,43)})
        # Domestic LLC, owner above 50%, small partnership filing all schedules,
        # reportable payments and filed 1099s, designated individual PR, no election.
        us.update({"c2_1[2]": "/3", "c2_3": "/1", "c2_6": "/1", "c3_7": "/1", "c3_8": "/1"})
        for page, no in [(2, (2,4,5,7,8,9,10,11,12,13)), (3, (1,2,5,6,9,10,11,12,13,14,15,16)), (4, (1,2,3,4,6))]:
            us.update({f"c{page}_{j}[1]": "/2" for j in no})
        # Cash plus two notes, book net after service payments, tax capital adjusted
        # for the guaranteed payment on M-2. Both LLC members use analysis row 2b.
        us.update(f6_09=12000+service, f6_10=8000, f6_15=11000, f6_17=us["f1_16"],
                  f6_87=11000, f6_95=400, f6_97=300, f6_111=600, f6_113=500, f6_119=10000,
                  f6_123=11000, f6_126=20000, f6_129=service or None, f6_133=20000+service, f6_140=0,
                  f6_142=10000, f6_143=2000, f6_148=32000+service, f6_152="Guaranteed payments" if service else None,
                  f6_154=6000+service)
        state.update({1003: firm, 1004: sos, 1006: ein, 1007: office, 1009: town, 1010: "CA",
                      1011: postal, "1015 RB": "/0", 1018: "04/07/2021", 1038: 800,
                      2007: "561720", 2008: "Janitorial", 2009: "Office cleaning",
                      3032: side+"@example.org", 3033: f"559555010{1+n}"})
        # Published "No" appearance names vary between California questions.
        state.update({f"{j} RB": "/No" for j in (1024,1025,1026)})
        state.update({f"{j} RB": "/1" for j in (2011,2012,*range(2015,2023),*range(2026,2032),3003,3010,3014,3017)})
        state.update({f"{j} RB": "/0" for j in (2013,2014,2025,3012,3013,3015)})
        state.update({4018: 0, 4019: 30000, 4021: 30000, 4030: 30000, 4031: 0, 4033: 0, 4034: 0,
                      4038: 0, 4039: 0, 4040: 0, 5016: service or None, 5018: service or None, 5022: service or None, 5105: 800,
                      5107: 6200, 5122: 800, 5125: 12480+service, 5126: 8320, 6001: 11000,
                      6002: state[1019], 6045: 11000, 6049: 400, 6050: 300, 6057: 600, 6058: 500,
                      6061: 10000, 6063: 11000, 6065: 20000, 6067: service or None, 6072: 800, 6073: 20800+service,
                      6080: 0, 6082: 10000, 6083: 2000, 6085: 20000, 6087: 32000, 6088: 6000, 6091: 6000, 7011: 30000})
        for i, pct in enumerate([60,40]):
            partner, number, address, place, code = ((owner,tax_id.replace("-", ""),street,city,zip_code)
                if not i else ("Other Partner",f"56789012{n}",office,town,postal))
            k1 = entity[f"K1-{i+1:02}"]
            ck = entity[f"CAK1-{i+1:02}"]
            k1.update(f1_6=ein, f1_7=firm+"\n"+office+", "+town+", CA "+postal, f1_8="e-file",
                      f1_9=number, f1_10=partner+"\n"+address+", "+place+", CA "+code,
                      c1_5="/1", f1_13="INDIVIDUAL", f1_20=0, f1_21=0, f1_22=0, f1_23=0,
                      f1_24=pct*10, f1_25=pct*8, c1_10="/1", f1_26=pct*100, f1_27=pct*20,
                      f1_29=0, f1_30=pct*60, f1_38=0, Line14="A", f1_61="C",
                      Line19="A" if i or not service else "F", f1_89=pct*60, f1_90="D", f1_91=pct*2,
                      f1_95="X*", f1_96="STMT")
            k1["c1_4[1]" if i else "c1_4"] = "/2" if i else "/1"
            k1["c1_11[1]"] = "/2"
            k1.update({f"f1_{j}": pct for j in range(14,20)})
            ck.update({1003: partner, 1004: number, 1005: address, 1006: place, 1007: "CA",
                       1008: code, 1009: ein.replace("-", ""), 1010: sos, 1011: firm, 1012: office,
                       1013: town, 1014: "CA", 1015: postal, "1016 RB": "/See instructions. (1) Individual",
                       "1027 RB": "/1", 1040: 0, 1041: 0, 1042: 0, 1043: 0, 1044: pct*10,
                       1045: pct*8, "2004 RB": "/0", "2005 RB": "/1", 2007: pct*100,
                       2008: pct*20, "2009A": 0, 2010: pct*60, 3072: pct*8,
                       3075: pct*62, 3089: "See attached", 3090: "See attached"})
            ck.update({j: "0000" if j%2 else pct for j in range(1028,1040)})
            if not i:
                ck["1045B CB"] = "/Yes"
                if service:
                    ck.update({2024: service, 2026: service, 2032: service})


def check_fields(fields, expected, label, reference=None):
    # Detect unexpected answers as well as missing ones. An unchanged blank
    # or an Off button is not an answer. Never put identity data in failures.
    actual = {}
    for name, field in fields.items():
        value = field.get("/V")
        if value is None or str(value) == "" or (field.get("/FT") == "/Btn" and str(value) == "/Off"):
            continue
        short = re.sub(r"\[0\]$", "", name.split(".")[-1])
        short = re.sub(r"^(?:540_form_|.* - )", "", short)
        if short in actual:
            raise ValueError(f"{label} ambiguous populated field {short}")
        actual[short] = str(value)
    if reference is not None:
        different = [str(k) for k, value in reference.items() if actual.get(str(k)) != str(value)]
        if different:
            raise ValueError(f"{label} OpenTaxSolver comparison failed on fields {sorted(different)}")
    wanted = {str(k): str(v) for k, v in expected.items() if v is not None}
    unexpected = actual.keys() - wanted.keys()
    missing = wanted.keys() - actual.keys()
    changed = {k for k in actual.keys() & wanted.keys() if actual[k] != wanted[k]}
    if unexpected or missing or changed:
        raise ValueError(f"{label} unexpected {sorted(unexpected)}, missing {sorted(missing)}, changed {sorted(changed)}")
    return len(actual)


def delivery_files(who, allocated, names):
    """Numbered originals and statements for the benchmark facts, independent of the kit manifest."""
    if who == "home":
        us = ["1040", "S1", "S2", "E", "SE-primary"]
        if not allocated:
            us.append("SE-spouse")
        us += ["8812", "8995", "4562-A", "4562-B"]
        state = ["CA540", "CAAdj"]
    else:
        us = ["1065", "K1-01", "StatementA-01", "ActivityAJ-01", "ObligationX-01",
              "K1-02", "StatementA-02", "ActivityAJ-02", "ObligationX-02",
              "B1", "ScheduleK-20c", "ScheduleK-AJ"]
        state = ["CA568", "CAK1-01", "CAReceipts-01", "CAK1-02", "CAReceipts-02", "CA568-B21"]
    result = {doc: f"{scope}/{i:03}-{doc}.pdf"
              for scope, items in (("Federal", us), ("California", state))
              for i, doc in enumerate(items, 1)}
    required = list(result.values())
    if who == "home":
        required.extend(result[doc].replace("Federal/", "Federal-Copy/") for doc in us)
    if names != required + ["START.txt"]:
        raise ValueError(f"{who} incomplete or unexpected saved return set")
    return result


def photo_example(target, folder, fixture, *, live_vision=False):
    """Export only the known synthetic wage image and its verified six-return case."""
    image = fixture.read_bytes()
    digest = hashlib.sha256(image).hexdigest().upper()
    if digest != "3A72F313DA46B5121A359C7523743731CDE3B7E59CA69382FC6FEFC8360F5A13":
        raise ValueError("Expected the repository's linked 2025 synthetic W-2")
    home = expectation()["home"]
    us, ca, e = home["1040"], home["CA540"], home["E"]
    wages = us["f1_47"]
    proposal = {"form": "W-2", "taxYear": 2025, "wages": wages, "withheld": us["f2_17"],
                "states": [{"code": "CA", "wages": wages, "withheld": ca[3011]}], "unclear": False}
    if not live_vision and json.loads((folder / "linked-ocr.json").read_text(encoding="utf-8")) != {"digest": digest, "proposal": proposal}:
        raise ValueError("OCR results do not match the verified household")
    for case in ("household", "north", "south"):
        name = f"annual-{case}25.txt"
        prefix = "live" if live_vision else "ocr"
        reply = (folder / (f"forms-{prefix}-" + name)).read_bytes()
        if not reply or reply != (folder / ("forms-" + name)).read_bytes():
            raise ValueError(f"Wrong agent reply for linked {case}")

    # The same benchmark values have just been compared to the saved agency entries.
    values = dict(wages=wages, federal=us["f2_17"], state=ca[3011], rent=e["f1_84"], business=e["f2_47"],
                  north=e["f2_19"], south=e["f2_24"], extra=e["f2_78"], adjustment=us["f1_74"],
                  agi=us["f1_75"], addition=ca[2022], california=ca[2023], us_tax=us["f2_16"],
                  ca_tax=ca[3010], us_due=us["f2_35"], ca_due=ca[5006])
    template = Path(__file__).parent / "return-forms/examples/2025-w2.html"
    if live_vision:
        question = (folder / "forms-social-live25.txt").read_text(encoding="utf-8")
        assignment = [line for line in question.splitlines() if line.startswith("Schedule SE jobs · ")]
        if len(assignment) != 1 or not re.fullmatch(
                r"Schedule SE jobs · joint [0-9a-f]{16} 120000\.00,120000\.00,0\.00", assignment[0]):
            raise ValueError("Expected the actual Schedule SE question for the linked W-2")
        if home["SE-primary"]["f1_14"] != 120000 or home["SE-spouse"]["f1_14"] != 0:
            raise ValueError("The two Schedule SE wage totals must agree with the selected recipient")
    method = ("A local vision model read the W-2. The first spouse received this job. Box 3 and the blank tips box give $120,000 on that spouse’s Schedule SE, line 8a. The other spouse has zero."
              if live_vision else "Windows OCR read five fields at fixed positions on this test image.")
    index = Template(template.read_text(encoding="utf-8")).substitute(
        method=method, **{k: f"${v:,}" for k, v in values.items()})
    output = io.BytesIO()
    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("index.html", index)
        archive.writestr("synthetic-w2.png", image)
        for key in ("home", "north", "south"):
            prefix = str(target) + ("" if key == "home" else ".linked-" + key)
            for scope in ("US", "CA"):
                archive.write(prefix + "." + scope + ".pdf", key + "-" + scope + ".pdf")
        if set(archive.namelist()) != set(re.findall(r'href="([^"]+)"', index)) | {"index.html"}:
            raise ValueError("Check the W-2 example links")
    return output.getvalue()


def verify_signatures(saved):
    """Match the paper instructions to the actual signer fields in each example."""
    import pypdfium2 as pdfium

    household = [("1040", 2, "Both spouses", ("Your signature Date", "Spouse’s signature")),
                 ("CA540", 6, "Both spouses", ("Your signature Date", "Spouse’s/RDP’s signature"))]
    company = [("1065", 1, "Partner or LLC member", ("Signature of partner or limited liability company member Date",)),
               ("CA568", 3, "Authorized member or manager", ("Signature of authorized member or manager Date",))]
    for who in ("home", "north", "south"):
        for variant in ("filled", "late"):
            name = f"{who}-{variant}.zip"
            with zipfile.ZipFile(io.BytesIO(saved.read(name))) as pdfs:
                files = delivery_files(who, False, pdfs.namelist())
                notes = pdfs.read("START.txt").decode("utf-8").splitlines()
                instructions = [line for line in notes if "sign and date" in line]
                targets = household if who == "home" else company
                if instructions != [f"{signer} · sign and date {form} on PDF page {number} if filing on paper."
                                    for form, number, signer, _ in targets]:
                    raise ValueError(f"{name} has incorrect signer or signature page guidance")
                for form, number, _, labels in targets:
                    with pdfium.PdfDocument(pdfs.read(files[form])) as pdf:
                        page = pdf[number-1]
                        text = " ".join(page.get_textpage().get_text_bounded().split())
                        if any(label not in text for label in labels):
                            raise ValueError(f"{name} missing {form} signer on page {number}")


def example(target, guides):
    """Preserve only the synthetic two-earner walkthrough, never the working directory."""
    index = (Path(__file__).parent / "return-forms/examples/2025.html").read_text(encoding="utf-8")
    output = io.BytesIO()
    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("index.html", index)
        for key in ("home", "north", "south"):
            prefix = str(target) + ("" if key == "home" else ".linked-" + key)
            archive.writestr(key + "-guide.html", guides[key])
            archive.write(prefix + (".filled-personal" if key == "home" else ".filled-LLC"), key + "-filled.zip")
            if key == "home":
                archive.write(prefix + ".late-personal", "home-late.zip")
            else:
                archive.write(prefix + ".filled-K1-01", key + "-member.zip")
                archive.write(prefix + ".late-LLC", key + "-late.zip")
            for scope, region in (("US", "Federal"), ("CA", "California")):
                archive.write(prefix + "." + scope + ".pdf", "review/" + key + "-" + region + ".pdf")
    with zipfile.ZipFile(output) as saved:
        links = {path.split("#")[0] for path in re.findall(r'href="([^"]+)"', index)}
        if set(saved.namelist()) != links | {"index.html"} or saved.testzip() is not None:
            raise ValueError("Wrong synthetic example contents")
        verify_signatures(saved)
    return output.getvalue()


def verify_late_household(target, second_reader=None):
    """Compare all saved agency entries and the three separate remittances for the same household."""
    def check_record(raw, fields, label):
        record = PdfReader(io.BytesIO(raw), strict=True).get_fields()
        total = check_fields(record, fields, label)
        if second_reader:
            second_reader(raw, record, label, total)
        return total

    expected = expectation(False, 2, True, withholding=(16500, 1800))
    filing_entries(expected, False)
    count = 0
    home = expected["home"]
    for i, (name, owner) in enumerate((("Birch Rentals", "123-45-6789"), ("Loft Rentals", "234-56-7890"))):
        home["8995"].update({f"f1_{9+3*i:02}": name, f"f1_{10+3*i}": owner})
    ca = home["CA540"]
    ca[5003] = 127
    ca[5006] = ca[5002] + ca[5003]
    with zipfile.ZipFile(str(target) + ".late-personal") as pdfs:
        files = delivery_files("home", False, pdfs.namelist())
        for doc, fields in home.items():
            raw = pdfs.read(files[doc])
            if files[doc].startswith("Federal/") and pdfs.read(files[doc].replace("Federal/", "Federal-Copy/")) != raw:
                raise ValueError(f"Stale late federal copy of {doc}")
            count += check_record(raw, fields, f"late household {doc}")
    voucher = PdfReader(str(target) + ".late-payment", strict=True)
    if str(voucher.pages[0]["/Annots"][-1].get_object().get("/V")) != str(ca[5006]):
        raise ValueError("Wrong Form 540 remittance")
    statement_rows = 0
    for who, charge in (("north", 33), ("south", 57)):
        forms = expected[who]
        del forms["1065"]["c2_6"]
        forms["1065"]["c2_6[1]"] = "/2"
        forms["CA568"].update({2005: charge, 2006: charge})
        if who == "north":
            for member in ("K1-01", "K1-02"):
                forms[member]["f1_8"] = "Ogden, UT"
        prefix = str(target) + ".linked-" + who
        with zipfile.ZipFile(prefix + ".late-LLC") as pdfs:
            notes = pdfs.read("START.txt").decode("utf-8")
            if ("9 required returns during 2025" in notes) != (who == "north"):
                raise ValueError(f"Wrong paper filing basis for {who}")
            if ("10-point Helvetica Light Standard" in notes) != (who == "north"):
                raise ValueError(f"Wrong federal paper print guidance for {who}")
            files = delivery_files(who, False, pdfs.namelist())
            statement_rows += check_statements(pdfs, files, who, False, True)
            for doc, fields in forms.items():
                count += check_record(pdfs.read(files[doc]), fields, f"late {who} {doc}")
        # 3588 is delivered separately from each company's prepared originals.
        reader = PdfReader(prefix + ".late-payment", strict=True)
        slots = reader.pages[0]["/Annots"]
        if len(slots) != 12 or str(slots[-1].get_object().get("/V")) != str(charge):
            raise ValueError(f"Wrong {who} Form 568 remittance")
    print(f"Late calendar-year filing · {count} entries, {statement_rows} statement rows and three separate vouchers verified", flush=True)


def verify(target, allocated=False, reference=None, rental_count=0, *, ordinary=False, withholding=(16500, 1800)):
    expected = expectation(allocated, rental_count, ordinary, withholding=withholding)
    filing_entries(expected, allocated)
    for i in range(rental_count):
        name, owner = [("Birch Rentals", "123-45-6789"), ("Loft Rentals", "234-56-7890")][2-rental_count+i]
        expected["home"]["8995"].update({f"f1_{9+3*i:02}": name, f"f1_{10+3*i}": owner})
    count = 0
    checked = statement_rows = 0
    for who, forms in expected.items():
        path = target if who == "home" else str(target) + ".linked-" + who
        # Compare the actual downloads a filer keeps, including every numbered
        # agency PDF. Print and working copies are checked in verify_print_sets.
        with zipfile.ZipFile(str(path) + (".filled-personal" if who == "home" else ".filled-LLC")) as pdfs:
            files = delivery_files(who, allocated, pdfs.namelist())
            if who != "home":
                statement_rows += check_statements(pdfs, files, who, allocated, ordinary)
            for name, fields in forms.items():
                raw = pdfs.read(files[name])
                external = reference.get(name) if reference is not None and who == "home" else None
                count += check_fields(PdfReader(io.BytesIO(raw), strict=True).get_fields(), fields, f"{who} {name}", external)
                checked += len(external or {})
    if reference is not None:
        if checked != (94 if allocated else 106) + rental_count or checked != sum(map(len, reference.values())):
            raise ValueError("Incomplete 2025 household comparison")
        if not allocated and not ordinary:
            print("Schedule SE primary line 12 · OTS cents 2119.43, whole-dollar lines 1718 + 402 = 2120. "
                  "Both joint totals agree.", flush=True)
        print(f"OpenTaxSolver 23.07 · {checked} household PDF entries reconciled", flush=True)
    print(f"2025 independent comparison passed for {count} PDF entries and {statement_rows} statement rows across all six returns", flush=True)
