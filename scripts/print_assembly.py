"""Compile the reviewed annual print orders and original PDF page artwork.

Only run on the digest-checked agency PDFs. The offline writer reuses the
printed artwork and widget positions without PDF parsing or active forms.
"""
from base64 import b64encode
from datetime import date
from io import BytesIO
import re

from pypdf import PdfReader, PdfWriter
from pypdf.generic import ArrayObject, DecodedStreamObject, DictionaryObject, IndirectObject, NameObject as N
from official_pdf import pdf_token, require


def validate_postal(profile, rules):
    postal = rules["postal"]
    year = rules["year"]
    require(postal["method"] == "original-resident-usps-v1" and postal["state"] == "CA"
            and len(postal["forms"]) == 2, "Check postal scope")
    payments = profile["Payments"]
    require(payments["year"] == year, "Check postal payment year")
    methods = [("1040", "enclosure", "check", "1040V", "www.irs.gov"),
               ("CA540", "balance-and-enclosure", "paper", "CA3582", "www.ftb.ca.gov")]
    for rule, (form, route, check, voucher, host) in zip(postal["forms"], methods):
        match = [p for p in payments["personal"] if p["form"] == form]
        require(len(match) == 1 and rule["form"] == form and rule["route"] == route and
                rule["line"] == match[0]["due"] and rule["withCheck"] == check and
                rule["voucher"] == match[0]["voucher"] == voucher, "Check postal balance routing")
        if form == "CA540":
            late = match[0]["late"]
            dates = [late[k] for k in ("paymentDate", "extended")]
            require(late["method"] == "resident-interest-v1" and
                    [late[k] for k in ("line", "credit", "remaining", "before", "refund")] ==
                    ["112", "98", "99", "111", "115"] and
                    all(isinstance(d, str) and date.fromisoformat(d).isoformat() == d and
                        date.fromisoformat(d).year == year+1 for d in dates) and dates[0] < dates[1] and
                    match[0]["instructions"] == f"https://www.ftb.ca.gov/forms/{year}/{year}-540-instructions.html",
                    "Check Form 540 interest, deadlines and final balance")
        require(all(rule[k].startswith("https://" + host + "/") and "?" not in rule[k]
                    for k in ("instructions", "source")) and str(year) in rule["instructions"],
                "Check postal instructions and year")
        require(rule["withPayment"] != rule["withoutPayment"] and
                all(isinstance(addr, list) and len(addr) in (2, 3) and
                    all(isinstance(line, str) and line and line.isprintable() for line in addr) and
                    re.fullmatch(r"[A-Za-z ]+, [A-Z]{2} [0-9]{5}-[0-9]{4}", addr[-1])
                    for addr in (rule["withPayment"],rule["withoutPayment"])), "Check postal destinations")
        require(all(rule[k].strip() for k in ("title","agency","attachments")), "Check postal checklist")


def validate_partnership_filing(profile, rules):
    policy, year = rules["partnershipFiling"], rules["year"]
    payments = profile["Payments"]
    require(policy["method"] == "original-ca-partnership-usps-v1" and payments["year"] == year
            and policy["instructions"] == f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf#page=5"
            and policy["waiver"] == "https://www.ftb.ca.gov/tax-pros/efile/business-eFile-waiver-request.asp"
            and policy.get("k1Print") == "10-point Helvetica Light Standard"
            and policy.get("paperEntry") == {"method": "local-k1-v1",
                                             "postscript": "HelveticaLTStd-Light", "points": 10}
            and all(type(policy[k]) is int and policy[k] > 0 for k in ("requiredReturns", "maxPaperPartners")),
            "Check the partnership filing edition")
    count = policy.get("count")
    require(isinstance(count, dict) and count.get("method") == "federal-required-calendar-v1" and
            count.get("categories") == ["income", "information", "employment", "excise", "other"] and
            count.get("regulation") == f"https://www.govinfo.gov/content/pkg/CFR-{year}-title26-vol20/pdf/CFR-{year}-title26-vol20-sec301-6011-3.pdf",
            "Check the calendar-year federal return count and regulation")
    calendar = policy["calendar"]
    dates = [calendar[k] for k in ("regular", "federalExtended", "californiaExtended")]
    require(calendar["method"] == "domestic-original-v1" and
            all(isinstance(d, str) and date.fromisoformat(d).isoformat() == d and
                date.fromisoformat(d).year == year+1 for d in dates) and
            all(d > dates[0] for d in dates[1:]) and
            calendar["federal"] == f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf#page=30" and
            calendar["extension"].startswith("https://www.irs.gov/") and
            calendar["california"].startswith("https://www.ftb.ca.gov/"),
            "Check calendar-year partnership deadlines and election authority")
    require(len(payments["business"]) == 1, "Check business payment coverage")
    ca = payments["business"][0]
    require(ca["form"] == "CA568" and ca["mail"] == "efile" and ca["due"] == "21" and ca["charges"] == "20"
            and ca["annual"]["voucher"] == "CA3522" and ca["voucher"] == "CA3588"
            and ca["instructions"] == rules["activityCodes"]["ftb"], "Check Form 568 payment methods")
    federal = policy["federal"]
    require(len(federal) == 3 and federal[:2] == ["Department of the Treasury", "Internal Revenue Service"]
            and re.fullmatch(re.escape(rules["filingCenter"]["paper"]) + r" [0-9]{5}-[0-9]{4}", federal[-1]),
            "Check Form 1065 mailing address against the item C filing center")
    require(policy["withPayment"] != policy["withoutPayment"]
            and all(len(address) == 3 and address[0] == "Franchise Tax Board"
                    and re.fullmatch(r"PO Box [0-9]+", address[1])
                    and re.fullmatch(r"[A-Za-z ]+, CA [0-9]{5}-[0-9]{4}", address[-1])
                    for address in (policy["withPayment"], policy["withoutPayment"])),
            "Check Form 568 mailing addresses")


def validate_installments(rules):
    policy = rules["installments"]
    year = rules["year"]
    require(policy["method"] == "regular-calendar-v1" and policy["priorYear"] == year-1 and
            set(policy) == {"method", "priorYear", "due", "federal", "california"},
            "Check installment method and prior year")
    dates = policy["due"]
    require(isinstance(dates, list) and len(dates) == 4 and
            all(isinstance(d, str) and date.fromisoformat(d).isoformat() == d and
                date.fromisoformat(d).year == year + (i == 3) for i, d in enumerate(dates)) and
            dates == sorted(set(dates)), "Check calendar-year installment due dates")
    for region in ("federal", "california"):
        rule = policy[region]
        keys = {"minimum", "currentPercent", "highAgi", "highPercent"}
        if region == "california":
            keys.add("currentOnlyAgi")
        require(set(rule) == keys | {"shares", "penaltyLine"} and
                all(type(rule[k]) is int and 0 < rule[k] <= 10000000 for k in keys) and
                rule["currentPercent"] <= 100 and 100 <= rule["highPercent"] <= 200 and
                (region == "federal" or rule["currentOnlyAgi"] > rule["highAgi"]) and
                isinstance(rule["penaltyLine"], str) and re.fullmatch(r"[1-9][0-9]{0,2}", rule["penaltyLine"]),
                "Check installment limits for " + region)
        shares = rule["shares"]
        require(isinstance(shares, list) and len(shares) == len(dates) and
                all(type(v) is int and 0 <= v <= 100 for v in shares) and sum(shares) == 100,
                "Check installment shares for " + region)


def validate_dependents(profile, rules):
    policy = rules["dependents"]
    keys = {"slots", "creditUnder", "eicSkipUnder", "studentMonths", "disabilityMonths", "residenceFloor"}
    require(set(policy) == keys | {"method"} and policy["method"] == "qualifying-child-v1" and
            all(type(policy[k]) is int and policy[k] > 0 for k in keys) and
            policy["slots"] <= 2 and policy["creditUnder"] <= policy["eicSkipUnder"] <= 19 and
            policy["studentMonths"] <= 12 and policy["disabilityMonths"] <= 120 and
            6 < policy["residenceFloor"] <= 12, "Review qualifying child rules")
    identity = {"first", "last", "relation", "ssn"}
    flags = {"resident", "us", "ctc", "student", "disabled"}
    sections = {"1040": identity | flags, "CA540": identity, "EIC": {"name", "ssn", "relation", "months"}}
    pages = {row["kind"]: row["pages"] for row in rules["state"] + rules["federal"]}
    require(set(profile["DependentFields"]) == set(sections), "Review dependent forms")
    for kind, names in sections.items():
        fields = profile["DependentFields"][kind]
        expected = {name + str(i): name in flags for name in names for i in range(policy["slots"])}
        if kind == "EIC":
            expected.update({f"birth{i}{j}": False for i in range(policy["slots"]) for j in range(4)})
        require(set(fields) == set(expected) and
                all(isinstance(v, list) and len(v) == 2 + expected[k] and
                    type(v[0]) is int and 1 <= v[0] <= pages[kind] and type(v[1]) is int and v[1] >= 0 and
                    (not expected[k] or isinstance(v[2], str) and v[2]) for k, v in fields.items()) and
                len({tuple(v[:2]) for v in fields.values()}) == len(fields),
                "Review dependent fields for " + kind)


def validate_residence(profile, rules):
    policy = rules["residence"]
    require(policy["method"] == "ca-resident-v1" and policy["state"] == "CA" and
            policy["priorYear"] == rules["year"] - 1 and policy["minimumAge"] == 18 and
            type(policy["electionDollars"]) is int and policy["electionDollars"] > 0 and
            policy["suffixes"] and all(re.fullmatch("[A-Z]{1,4}", x) for x in policy["suffixes"]),
            "Review filing and residence rules")
    rent = policy["renter"]
    require(type(rent["months"]) is int and 1 <= rent["months"] <= 12 and
            all(type(rent[s][key]) is int and 0 < rent[s][key] <= 1000000
                for s in ("single", "joint") for key in ("maximumAgi", "credit")) and
            type(rent["joint"]["separateHomes"]) is int and
            0 < rent["joint"]["separateHomes"] <= rent["joint"]["credit"] and
            rent["single"]["maximumAgi"] <= rent["joint"]["maximumAgi"], "Check renter limits")
    required = {"1040": "phone email fund spouseFund",
                "CA540": "suffix spouseSuffix priorLast spousePriorLast county same physicalStreet "
                         "physicalUnit physicalCity physicalState physicalZip email phone 46",
                "CAP": "III11 III15a III15b III15c"}
    pages = {row["kind"]: row["pages"] for row in rules["state"] + rules["federal"]}
    for kind, labels in required.items():
        fields = profile["FilingFields"][kind]
        require(set(fields) == set(labels.split()) and
                len({tuple(slot[:2]) for slot in fields.values()}) == len(fields) and
                all(type(p) is int and 1 <= p <= pages[kind] and type(i) is int and i >= 0
                    for p, i, *_ in fields.values()), "Review residence fields for " + kind)


def validate_deposit(profile, rules):
    policy, bindings = rules["deposit"], profile["DepositFields"]
    us, ca = policy["federal"], policy["california"]
    folder = rules["prepared"].get("federalCopyFolder")
    require(policy.get("editable") == "private-originals-v1" and
            isinstance(folder, str) and 1 <= len(folder) <= 48 and
            all(c.isascii() and (c.isalnum() or c == "-") for c in folder) and
            folder.lower() not in ("federal", "california", "member"), "Invalid private original or federal copy configuration")
    require(type(policy["minimum"]) is int and policy["minimum"] >= 1 and
            type(policy["accountLength"]) is int and 0 < policy["accountLength"] <= 17 and
            policy["routingRanges"] and all(type(a) is int and type(b) is int and 1 <= a <= b <= 99
                                            for a, b in policy["routingRanges"]), "Invalid deposit limits")
    for region, rows in [(us, rules["federal"]), (ca, rules["state"])]:
        require(region["main"] == rows[0]["kind"] and type(region["count"]) is int and
                1 <= region["count"] <= 9 and len({region[k] for k in ("over", "refund", "credit")}) == 3,
                "Check the refund lines and destination")
    split = us["split"]
    require(any(row["kind"] == split and row.get("keep") == list(range(2, row["pages"]+1))
                for row in rules["federal"]) and split not in rules["federalCopyExceptions"],
            "Check split deposit attachment")
    for name, count, keys in [(us["main"], 1, {"split"}), (ca["main"], ca["count"], set()),
                              (split, us["count"], {"year", "names", "ssn", "total"})]:
        labels = ["route", "account", "checking", "savings"]
        if name != us["main"]:
            labels.append("deposit")
        keys.update(label+str(i+1) for i in range(count) for label in labels)
        targets = bindings[name]
        require(set(targets) == keys and len(set(tuple(row[:2]) for row in targets.values())) == len(keys)
                and all(type(p) is int and p > 0 and type(i) is int and i >= 0
                        for p, i, *_ in targets.values()), "Check direct deposit fields")


def validate_minimum_tax(profile, rules):
    policy = rules["minimumTax"]
    require(policy["method"] == "ordinary-income-v1", "Unreviewed minimum tax method")
    for region in ("federal", "california"):
        rule = policy[region]
        for status in ("single", "joint"):
            fields = rule[status]
            require(all(type(v) is int and 0 < v <= 100000000 for v in fields.values())
                    and fields["exemption"] < fields["phaseout"], "Check exemption and phaseout")
        for key, value in rule.items():
            if key.endswith("Bps"):
                require(type(value) is int and 0 < value <= 10000, "Check rate in basis points")
        require(rule["phaseoutBps"] > 0, "Missing phaseout")
    us, ca = policy["federal"], policy["california"]
    require(ca["businessExclusion"] == {
        "method": "positive-schedule-e-v1", "rent": "3", "net": "21", "partnership": "32",
        "annualAdjustment": "I5C", "seDeduction": "15", "businessLine": "17"
    }, "Check the reviewed Schedule P business exclusion lines")
    require(type(us["firstBand"]) is int and 0 < us["firstBand"] <= 10000000 and
            us["lowBps"] <= us["highBps"] and ca["rateBps"] and ca["medicalBps"] and
            type(ca["receiptsBelow"]) is int and 0 < ca["receiptsBelow"] <= 10000000 and
            all(ca[s]["itemizedLimit"] > 0 for s in ("single", "joint")), "Check minimum tax thresholds")
    keys = {"6251": "names ssn 1a 1b 2a 2i 4 5 6 7 9 10 11", "S2": "2 3", "1040": "17",
            "CAP": "names ssn 1 2 3 5 10 14 15 17 19 21 22 23 24 25 26", "CA540": "61"}
    for doc, labels in keys.items():
        fields = profile["MinimumTaxFields"][doc]
        require(set(fields) == set(labels.split()) and len({tuple(slot) for slot in fields.values()}) == len(fields)
                and all(type(page) is int and page > 0 and type(i) is int and i >= 0
                        for page, i in fields.values()), "Review minimum tax PDF fields for " + doc)
        rows = rules["state" if doc.startswith("CA") else "federal"]
        require(any(row["kind"] == doc and not row.get("keep") for row in rows), "Missing minimum tax form")


def validate_care(profile, rules):
    policy = rules["dependentCare"]
    require(policy["method"] == "work-related-care-v1", "Unreviewed care method")
    require(all(type(policy[k]) is int and 0 < policy[k] <= 1000000
                for k in ("ageLimit", "one", "multiple", "benefitLimit", "providerLimit", "fundRows"))
            and policy["ageLimit"] <= 18 and policy["one"] <= policy["multiple"], "Invalid care limits")
    for key in ("creditPercent", "californiaPercent"):
        table = policy[key]
        require(table and (table[-1][0] is None) == (key == "creditPercent"), "Check care credit ceiling")
        previous = 0
        for i, (ceiling, percent) in enumerate(table):
            require(type(percent) is int and 10 <= percent <= 99 and
                    ((ceiling is None and i == len(table)-1) or type(ceiling) is int and ceiling > previous),
                    "Check care credit bands")
            previous = ceiling
    fields = profile["CareFields"]
    require(len(profile["CareOrganizations"]) == policy["providerLimit"] and
            all("paid"+str(i) in fields[doc] for doc in ("2441", "CA3506") for i in range(policy["providerLimit"]))
            and all("funds"+str(i) in fields["CA3506"] for i in range(policy["fundRows"])), "Invalid care row count")
    for doc, keys in (("2441", "3 6 8 9c 10 11 22no 25 26 31"), ("CA3506", "3 7 9 12 26 32 33"),
                      ("S3", "2 8"), ("1040", "20"), ("CAP", "III1 III2 III3 III5a III5b III5c"), ("CA540", "40")):
        require(set(keys.split()) <= set(fields[doc]), "Missing care credit transfer")
        rows = rules["state" if doc.startswith("CA") else "federal"]
        require(any(row["kind"] == doc and not row.get("keep") for row in rows), "Missing care form")


def validate(profile, business=False):
    rules = profile["BusinessAssembly" if business else "PersonalAssembly"]
    us, state = rules["federal"], rules["state"]
    require(rules["year"] == profile["Year"] and rules["revision"] > 0, "Wrong assembly edition")
    main = ("1065", "CA568") if business else ("1040", "CA540")
    year = rules["year"]
    federal_book = "1065" if business else "1040gi"
    state_book = "568" if business else "540"
    require(rules.get("originals") == {
        "method": "paired-xfdf-v1",
        "US": f"https://www.irs.gov/pub/irs-prior/i{federal_book}--{year}.pdf",
        "CA": f"https://www.ftb.ca.gov/forms/{year}/{year}-{state_book}-booklet.html"
    }, "Check original form instructions and edition")
    require(us and state and (us[0]["kind"], state[0]["kind"]) == main, "Wrong main returns")
    if not business:
        # Keep the household reader consistent with the entity writer for this
        # edition. A renumbered box must be reviewed on both sides of the transfer.
        entity = profile["BusinessAssembly"]
        earnings, annual = entity["nonfarmEarnings"], entity["annualTax"]
        require(rules.get("memberFiling") == {
            "method": "consistent-llc-k1-v1", "statement": main[1] + "-" + entity["state"][0]["kind"].removeprefix("CA"),
            "federal": f"https://www.irs.gov/pub/irs-prior/i1065sk1--{year}.pdf#page=1",
            "california": f"https://www.ftb.ca.gov/forms/{year}/{year}-568-k-1-instructions.html"
        }, "Check member filing instructions and the receiving return")
        require(rules.get("memberMatch") == {
            "method": "positive-ordinary-statements-v5", "federal": "K1", "california": "CAK1",
            "statement": next((row.get("memberStatement") for row in entity["federal"] if row["kind"] == "K1"), None),
            "receipts": next((row.get("memberStatement") for row in entity["state"] if row["kind"] == "CAK1"), None),
            "ordinary": earnings["ordinary"], "services": "4a", "capital": "4b", "total": earnings["services"],
            "earnings": earnings["net"], "gross": earnings["gross"],
            "adjustment": annual["memberAdjustment"], "stateIncome": "1d",
            "stateExpense": annual["memberExpense"], "scheduleE": "k",
            "distributions": {
              "method": "year-end-cash-v1", "cashCodes": ["A", "F"], "debtCode": "D",
              "slots": [["code19", "amount19"], ["code19Second", "amount19Second"]],
              "stateTotals": ["19bFed", "19dCA"], "contributed": "L2", "other": "L4", "withdrawn": "L5",
              "recourse": ["D4", "D5"], "excluded": ["D0", "D1", "D2", "D3"],
              "federal": f"https://www.irs.gov/pub/irs-prior/i1065sk1--{year}.pdf#page=6",
              "california": rules["memberFiling"]["california"]
            }
        }, "Check the member match against Schedule E, both K-1s and each member attachment")
    prepared = rules.get("prepared", {})
    require(prepared.get("method") == "filled-agency-v1", "Unknown filled form workflow")
    require(prepared.get("savedCheck") == "stored-zip-v1", "Unknown saved return comparison")
    for scope, rows in (("federal", us), ("california", state)):
        sign = prepared.get(scope, {})
        page = sign.get("signaturePage")
        first = rows[0]
        require(sign.get("form") == first["kind"] and type(page) is int and
                1 <= page <= first["pages"],
                "Check signature page and main return for " + scope)
    names = [row["kind"] for row in us + state]
    require(len(names) == len(set(names)), "Ambiguous document order")
    if not business:
        require(rules.get("rentalQbi") == {
            "method":"direct-162-current-year",
            "instructions":f"https://www.irs.gov/pub/irs-prior/i8995--{year}.pdf"
        }, "Check rental QBI method and instructions")
    if business:
        cash = rules["cashLoss"]
        require(cash["method"] == "current-nonfarm-fixed-v1" and cash["lossPercent"] == ["J2", "J3"] and
                type(cash["limitBasisPoints"]) is int and 0 < cash["limitBasisPoints"] < 10000 and
                cash["instructions"] == f"https://www.irs.gov/pub/irs-prior/i1065--{rules['year']}.pdf#page=7" and
                cash["regulation"] == "https://www.law.cornell.edu/cfr/text/26/1.448-2" and
                cash["management"] == "https://www.law.cornell.edu/uscode/text/26/1256",
                "Check the cash method loss test")
        center = rules["filingCenter"]
        require(center["method"] == "partnership-item-c-v1" and center["field"] == "center" and
                center["state"] == "CA" and center["electronic"] == "e-file" and
                re.fullmatch(r"[A-Za-z ]+, [A-Z]{2}", center["paper"]) and
                center["instructions"].startswith(f"https://www.irs.gov/pub/irs-prior/i1065--{rules['year']}.pdf#page=") and
                center["directory"] == "https://www.irs.gov/filing/where-to-file-your-taxes-for-form-1065" and
                profile["FilingFields"]["K1"][center["field"]] == [1, 9], "Check filing center and Schedule K-1 item C")
        require([r["kind"] for r in us[1:]] == ["K1", "B1", "B2"] and
                [r["kind"] for r in state[1:]] == ["CAK1"], "Check partnership schedule order")
        for row in us + state:
            member = row["kind"] in ("K1", "CAK1")
            require(row.get("perMember", False) is member and "instances" not in row and
                    (not member or not (row.get("keep") or row.get("populatedOnly"))),
                    "Check complete member forms")
            require(row.get("memberStatement") == {"K1": "StatementA", "CAK1": "CAReceipts"}.get(row["kind"]),
                    "Check member attachment")
        require(rules["annualTax"] == {
            "method":"fixed-profit-or-loss-shares-v2", "federalTaxes":"14", "stateTaxes":"B21",
            "stateAdjustment":"M1_4c", "memberAdjustment":"1c", "memberExpense":"18cd",
            "knownResidentsOnly":True
        } and {k: set(v) for k, v in profile["AnnualTaxFields"].items()} == {
            "CA568":{"K1c","K18cc","K18cd","K21aDiff","M1_4c","M1_4e"},
            "CAK1":{"1c","18cc","18cd"}
        }, "Check California annual tax adjustments")
        require(rules["servicePayments"] == {
            "method": "ordinary-services-v1", "capitalLabel": "Guaranteed payments",
            "federalDecrease": "M2_7", "stateExpense": "B14"
        } and {k: set(v) for k, v in profile["ServicePaymentFields"].items()} == {
            "1065": {"M1_3", "M2_7", "M2_7label"}, "CA568": {"4ad", "4cd", "M1_3"},
            "CAK1": {"4ad", "4cd"}
        }, "Check guaranteed services and tax capital reconciliation")
        require(rules["nonfarmEarnings"] == {
            "method":"ordinary-share-or-zero-v2", "net":"14a", "gross":"14c",
            "totalNet":"K14a", "totalGross":"K14c", "ordinary":"1", "services":"4c", "receipts":"1c"
        }, "Check nonfarm earnings and gross income codes")
        validate_member_instructions(rules["memberInstructions"], profile["Year"])
        delivery = rules["memberDelivery"]
        require(delivery.get("method") == "individual-k1-delivery-v1" and
                delivery.get("federal") == f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf#page=31" and
                delivery.get("california") == f"https://www.ftb.ca.gov/forms/{year}/{year}-568-booklet.html" and
                delivery.get("exception") == f"https://www.irs.gov/pub/irs-prior/i1065s23--{year}.pdf#page=2" and
                delivery.get("electionRule") == "https://www.law.cornell.edu/cfr/text/26/301.6221(b)-1#c_3" and
                type(delivery.get("notifyDays")) is int and 0 < delivery["notifyDays"] <= 365,
                "Check member delivery method, instructions and deadline")
        paragraphs = delivery.get("electionText")
        require(isinstance(paragraphs, list) and 1 <= len(paragraphs) <= 4 and
                all(isinstance(line, str) and 0 < len(line) <= 95 and line.strip() == line and
                    line.isascii() and line.isprintable() and not (set("<>") & set(line)) for line in paragraphs),
                "Check election notice layout")
        balances = rules["unrecognizedBalances"]
        require(balances["method"] == "verified-zero-704c-v1" and
                balances["federal"] == f"https://www.irs.gov/pub/irs-prior/i1065--{profile['Year']}.pdf#page=35" and
                balances["state"] == f"https://www.ftb.ca.gov/forms/{profile['Year']}/{profile['Year']}-568-booklet.html" and
                all(balances[doc] == ["net704Begin","net704End"] and
                    [profile["FilingFields"][doc][key] for key in balances[doc]] == slots
                    for doc, slots in [("K1", [[1,46],[1,47]]), ("CAK1", [[2,10],[2,11]])]),
                "Check beginning and ending 704(c) balances")
        fields = profile["FilingFields"]
        year = rules["year"]
        policy = rules["obligations"]
        require(policy["method"] == "recognized-payments-v1" and
                policy["federal"] == f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf#page=53" and
                policy["state"] == f"https://www.ftb.ca.gov/forms/{year}/{year}-568-k-1.pdf#page=1" and
                policy["marker"] == "X*" and policy["reference"] == "STMT" and
                policy["member"] == "ObligationX" and policy["third"] == ["codeX", "statementX"] and
                type(policy["maxItems"]) is int and 1 <= policy["maxItems"] <= 9 and
                set(policy["types"]) == {"guarantee", "restoration", "other"} and
                all(re.fullmatch("[A-Za-z ]{1,26}", v) for v in policy["types"].values()) and
                [fields["K1"][key] for key in policy["third"]] == [[1,104], [1,105]] and
                fields["K1"]["obligation"] == [1,37,"1"] and
                fields["CAK1"]["memberObligation"] == [1,51,"Yes"],
                "Check Form 1065 payment obligations and California item D")
        contact = rules["signer"]
        require(contact["method"] == "member-contact-v1" and contact["phoneDigits"] == 10 and
                type(contact["emailMax"]) is int and 1 <= contact["emailMax"] <= 55 and
                contact["source"] == f"https://www.ftb.ca.gov/forms/{year}/{year}-568-booklet.html" and
                fields["CA568"]["phone"] == [3,38] and fields["CA568"]["email"] == [3,37],
                "Check Form 568 authorized signer contact fields")
        require(rules["supportingSheets"] == {
            "method":"identified-llc-statements-v1", "returns":["1065","CA568"],
            "federal":f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf#page=10",
            "california":f"https://www.ftb.ca.gov/forms/{year}/{year}-568-booklet.html"
        }, "Check supporting statement destinations and instructions")
        require(rules["nonfarmAllocation"] == {
            "method":"review-gross-shares-v1",
            "source":f"https://www.irs.gov/pub/irs-prior/i1065--{year}.pdf#page=44"
        }, "Check nonfarm gross allocation comparison on the business activity review")
        require(rules["businessActivity"] == {
            "method":"single-ordinary-trade-v1",
            "source":f"https://www.irs.gov/pub/irs-prior/i1065--{profile['Year']}.pdf#page=60",
            "income":"8", "deductions":"22", "ordinary":"23", "memberOrdinary":"1",
            "marker":"AJ*", "reference":"STMT", "first":["codeZ","statement"], "second":["codeAJ","statementAJ"],
            "entity":"ScheduleK-AJ", "member":"ActivityAJ"
        } and profile["FilingFields"]["K1"]["codeAJ"] == [1,102] and
            profile["FilingFields"]["K1"]["statementAJ"] == [1,103],
            "Check the federal business activity statement and box 20 columns")
        receipts = rules["memberReceipts"]
        require(receipts["method"] == "year-end-interest-v1" and receipts["line"] == "20c" and
                receipts["columns"] == ["20cFed", "20cCA"] and receipts["marker"] == "See attached" and
                receipts["zones"] == ["EZ", "LAMBRA", "MEA", "TTA"] and
                set(profile["MemberReceiptFields"]) == {"CAK1"} and
                set(profile["MemberReceiptFields"]["CAK1"]) == set(receipts["columns"]),
                "Check member receipts and supplemental columns")
        require(rules["federalStatements"] == ["1065-21", "ScheduleK-20c", "ScheduleK-AJ"] and
                rules["stateStatements"] == ["CA568-B21"], "Check return statements")
    else:
        require(rules["partnershipLoss"] == {
            "method":"cash-outside-basis-v3", "stateExpense":"18c",
            "nonpassive":{"method":"fully-covered-v1", "scheduleELoss":"i", "seStop":"4c"},
            "steps":["income","cash","nondeductible","ordinaryLoss","passive"]
        }, "Check outside basis and passive loss ordering")
        rows = profile["PassiveAllocationRows"]
        require(type(rows) is int and 0 < rows <= 7, "Check passive allocation capacity")
        required = {f"{part}{index}{column}" for index in range(rows)
                    for part in ("VII", "VIII") for column in "nsabc"}
        require({k: set(v) for k, v in profile["PassiveAllocationFields"].items()} ==
                {"8582": required, "CA3801": required}, "Check both passive loss worksheets")
        require({k: set(v) for k, v in profile["PassiveAdjustmentFields"].items()} == {
            "CAAdj": {line + column for line in ("I5", "I10", "I27") for column in "BC"}
        }, "Check California Schedule E adjustments")
    for kind, labels in rules.get("lineLabels", {}).items():
        require(kind in names and set(labels) <= set(profile["Fields"][kind]) and
                all(re.fullmatch(r"[0-9]+[a-z]?", line) for line in labels.values()) and
                len(labels) == len(set(labels.values())), "Check printed line labels")
    previous = (0, "")
    for row in ([] if business else us[1:]):
        match = re.fullmatch(r"(\d+)([A-Z]?)", row["sequence"])
        require(match is not None, "Invalid attachment sequence")
        position = (int(match[1]), match[2])
        require(position > previous, "Check federal attachment order")
        previous = position
    for row in us + state:
        count, keep = row["pages"], row.get("keep", [])
        require(type(count) is int and 0 < count < 100 and len(set(keep)) == len(keep) < count and
                all(type(i) is int and 0 < i <= count for i in keep), "Invalid retained pages")
        require(type(row.get("populatedOnly", False)) is bool, "Invalid page selection")
        if row["kind"] in (us[0]["kind"], state[0]["kind"]):
            require(not keep and not row.get("populatedOnly") and "instances" not in row,
                    "Every main return page is required")
        if "instances" in row:
            ids = row["instances"]
            require(ids and len(ids) == len(set(ids)) and all(re.fullmatch("[A-Za-z0-9]+", v) for v in ids),
                    "Duplicate or invalid instance")
    if business:
        from business_activities import load
        codes = load(rules["year"], rules["activityCodes"])
        validate_partnership_filing(profile, rules)
        return dict(rules, activityCodes=codes)
    validate_postal(profile, rules)
    taxes = rules["surtaxes"]
    require(taxes == {"medicare": "8959", "investment": "8960", "additionalLines": ["11", "12"], "withholding": "25c"}
            and all({"kind": kind, "sequence": seq, "pages": 1} in us for kind, seq in (("8959","71"), ("8960","72"))),
            "Review individual surtax routing and attachment order")
    # Reviewed text widgets in the pinned PDFs. Counter a same-type field swap on rollover.
    for kind, mapping in {
            "8959": {str(n): n + 2 for n in range(1, 25)},
            "8960": dict(zip("1 2 3 4a 4b 4c 5d 6 7 8 9a 9b 9c 9d 10 11 12 13 14 15 16 17".split(),
                             [*range(3, 9), *range(12, 28)], strict=True)),
            "S2": {"11": 22, "12": 23}, "1040": {"25c": 19, "23": 15}}.items():
        require(all(profile["Fields"][kind].get(key) == [2 if kind == "1040" else 1, index]
                    for key, index in mapping.items()), "Review surtax fields for " + kind)
    social = rules["socialSecurity"]
    require(set(social) == {"method", "employeeBps"} and social["method"] == "w2-excess-v1" and
            type(social["employeeBps"]) is int and 0 < social["employeeBps"] < 10000 and
            set(profile["SocialSecurityFields"]) == {"S3"} and set(profile["SocialSecurityFields"]["S3"]) == {"11"},
            "Review Social Security withholding method and Schedule 3 field")
    validate_dependents(profile, rules)
    validate_residence(profile, rules)
    validate_installments(rules)
    validate_deposit(profile, rules)
    validate_minimum_tax(profile, rules)
    validate_care(profile, rules)
    exempt = rules["federalCopyExceptions"]
    require(len(set(exempt)) == len(exempt) and set(exempt) <= {r["kind"] for r in us[1:]}
            and rules["stateOnlyItemization"] in exempt, "Invalid state attachment rule")
    return rules


def validate_member_instructions(plan, year):
    require(set(plan) == {"method", "federal", "california"} and plan["method"] == "member-instructions-v1",
            "Check member instructions method")
    for region, doc, source, topics in (
        ("federal", "K1Guide", f"https://www.irs.gov/pub/irs-prior/i1065sk1--{year}.pdf",
         ["always", "always", "services", "earnings", "cash", "serviceCash", "debt", "qualified", "activity", "obligation"]),
        ("california", "CAK1Guide", f"https://www.ftb.ca.gov/forms/{year}/{year}-568-k-1-instructions.html",
         ["always", "always", "always", "services", "annual", "distribution", "memberObligation", "receipts"])
    ):
        guide = plan[region]
        require(set(guide) == {"id", "title", "source", "sections"} and guide["id"] == doc and
                guide["source"] == source, "Check the member instructions source and edition")
        sections = guide["sections"]
        require(all(len(row) == 3 for row in sections) and [s[0] for s in sections] == topics,
                "Check the member instructions topics")
        require(all(isinstance(s, str) and 0 < len(s) <= 320 and s.strip() == s and
                    all(" " <= c <= "~" or c == "·" for c in s) and not (set("<>") & set(s))
                    for s in [guide["title"], *(v for row in sections for v in row[1:])]),
                "Check plain text in member instructions")


def check_resource(item, first, last):
    if isinstance(item, IndirectObject):
        require(first <= item.idnum <= last and item.generation == 0, "Cross-document resource")
    elif isinstance(item, DictionaryObject):
        require(not {"/Annots", "/AA", "/OpenAction", "/JS", "/JavaScript", "/AcroForm", "/Launch",
                     "/EmbeddedFiles", "/XFA"}.intersection(item), "Active content in print resources")
        for value in item.values():
            check_resource(value, first, last)
    elif isinstance(item, ArrayObject):
        for value in item:
            check_resource(value, first, last)


class PrintAssembly:
    def __init__(self, profile):
        self.rules = {"personal": validate(profile), "business": validate(profile, business=True)}
        rows = [row for rules in self.rules.values() for row in rules["federal"] + rules["state"]]
        self.specs = {row["kind"]: row for row in rows}
        require(len(self.specs) == len(rows), "Duplicate print template")
        # One writer assigns stable, distinct IDs across all templates. Each
        # template's dependency closure stays independent for selective export.
        self.writer = PdfWriter()
        self.compiled = set()

    def add(self, kind, raw, plan):
        if kind not in self.specs:
            return
        spec = self.specs[kind]
        reader = PdfReader(BytesIO(raw), strict=True)
        require(kind not in self.compiled and len(reader.pages) == spec["pages"], "Review pages for " + kind)
        if "sequence" in spec:
            text = " ".join(reader.pages[0].extract_text().split())
            match = re.search(r"Sequence No\.\s*(\d+[A-Z]?)\b", text)
            require(match and match[1] == spec["sequence"], "Review attachment sequence for " + kind)
        first = len(self.writer._objects) + 1
        artwork, positions = [], {}
        for number, page in enumerate(reader.pages, 1):
            box = list(map(float, page.mediabox))
            require(page.rotation == 0 and page.cropbox == page.mediabox and page.user_unit == 1
                    and box[:2] == [0, 0] and abs(box[2]-612) < 0.1 and abs(box[3]-792) < 0.1,
                    "Unreviewed paper geometry")
            for ref in page.get("/Annots", []):
                field = ref.get_object()
                require(field["/Subtype"] == "/Widget" and ref.idnum not in positions, "Unexpected annotation")
                positions[ref.idnum] = [number, *map(float, field["/Rect"][:2])]
            if number in spec.get("keep", []):
                artwork.append(None)
                continue
            stream = DecodedStreamObject()
            stream.set_data(page.get_contents().get_data())
            obj = stream.flate_encode()
            obj[N("/Type")] = N("/XObject")
            obj[N("/Subtype")] = N("/Form")
            obj[N("/BBox")] = ArrayObject(page.mediabox)
            for key in ("/Resources", "/Group"):
                if key in page:
                    obj[N(key)] = page.raw_get(key).clone(self.writer)
            ref = self.writer._add_object(obj)
            artwork.append([ref.idnum, box[2], box[3]])
        for field in plan["fields"].values():
            for widget in field["widgets"]:
                widget["position"] = positions[widget["id"]]
        last = len(self.writer._objects)
        objects = self.writer._objects[first-1:last]
        for obj in objects:
            check_resource(obj, first, last)
        plan["print"] = dict(first=first, pages=artwork,
                             objects=[b64encode(pdf_token(obj)).decode("ascii") for obj in objects])
        self.compiled.add(kind)

    def finish(self):
        require(self.compiled == set(self.specs), "Missing print templates")
        return self.rules
