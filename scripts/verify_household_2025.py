"""Independent 2025 six-return benchmark. Read PDF values, never TaxPrep lines or field maps.

Use only with annual-{north,south,household}25. All facts below are synthetic.
The exercise assumes current-year payments, two eligible children, no other
items, and only the two operating businesses qualifying for simplified QBI.
References and what requires separate review are in finance-annual-rules.md.
"""
from decimal import Decimal as D, ROUND_HALF_UP
import io
import re
import zipfile

from pypdf import PdfReader


def dollars(amount):
    return int(D(amount).quantize(D(1), rounding=ROUND_HALF_UP))


def expectation(allocated=False):
    # North and South are two independent cash businesses. No inventory.
    # Both issued K-1s to their first member, one to each adult in the home.
    result = {}
    carry = []
    for side, rent, guaranteed in (("north", 6000, 3000), ("south", 7000, 2000)):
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
                  f6_149=withdrawn, f6_153=guaranteed, f6_155=ending)
        # 568 sides 1–2, B, K, L, M-1, M-2 and IW. The 3522 credit is a
        # separate fact from the tax included in the federal deductions.
        ca.update({1019: assets, 1027: sales, 1028: 0, 1029: annual, 1032: annual,
                   1033: 800, 1036: 800, 1040: 0, 1041: 0, 2010: 2,
                   4017: sales, 4032: guaranteed, 4041: rent+licenses, 4042: sales-california,
                   4043: california, 5001: federal, 5002: annual, 5003: california,
                   5024: guaranteed, 5106: annual, 5109: withdrawn+1000-debt,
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
    wages, withheld, ca_withheld = 120000, 16500, 1800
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
    extra = properties + businesses
    schedule.update(f1_84=properties, f2_47=businesses, f2_78=extra)
    home["S1"] = dict(f1_09=extra, f1_38=extra, f2_05=deductions, f2_30=deductions)
    home["S2"] = dict(f1_15=se_tax, f2_24=se_tax)
    agi = wages + extra - deductions
    standard = 31500
    benefit = dollars(min(sum(qbi), agi-standard)*D(".20"))
    home["8995"] = dict(f1_05=qbi[0], f1_08=qbi[1], f1_18=sum(qbi), f1_27=agi-standard, f1_31=benefit)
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


def compare(output, expected, label):
    # Field suffixes come from the published PDFs, including the leading
    # zeros in some IRS editions. Match strictly and reject ambiguity.
    fields = PdfReader(io.BytesIO(output), strict=True).get_fields()
    for key, number in expected.items():
        if isinstance(key, int) or key in ("2006A","2006B"):
            names = [n for n in fields if n.endswith(("_" + str(key), " - " + str(key)))]
        else:
            names = [n for n in fields if n.endswith("." + key + "[0]")]
        if len(names) != 1:
            raise ValueError(f"{label} {key} missing or ambiguous")
        value = str(fields[names[0]].get("/V", ""))
        # A member with no payments has an unused California K-1 line 4c.
        if isinstance(number, str):
            if value != number:
                raise ValueError(f"{label} {key} expected {number}, found {value!r}")
            continue
        if number is None:
            if value:
                raise ValueError(f"{label} {key} unexpected entry")
            continue
        if not re.fullmatch(r"-?[0-9]+", value) or int(value) != number:
            raise ValueError(f"{label} {key} expected {number}, found {value!r}")


def verify(target, allocated=False):
    expected = expectation(allocated)
    for who, forms in expected.items():
        path = target if who == "home" else str(target) + ".linked-" + who
        with zipfile.ZipFile(path) as pdfs:
            if allocated and who == "home" and "Federal/SE-spouse-review.pdf" in pdfs.namelist():
                raise ValueError("Unexpected second Schedule SE")
            for name, fields in forms.items():
                folder = "California" if name.startswith("CA") else "Federal"
                raw = pdfs.read(f"{folder}/{name}-review.pdf")
                compare(raw, fields, f"{who} {name}")
    count = sum(len(fields) for files in expected.values() for fields in files.values())
    print(f"2025 independent comparison passed for {count} PDF entries across all six returns", flush=True)
