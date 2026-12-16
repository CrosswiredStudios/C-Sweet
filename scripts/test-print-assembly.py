"""Regression checks for the reviewed print order, page scope and widget keys."""
import json
from pathlib import Path
import unittest

from print_assembly import PrintAssembly, validate


class PartnershipComparison(unittest.TestCase):
    def test_book_income_reconciles_to_both_cash_and_financing(self):
        from dataclasses import replace
        from partnership_reference_2025 import ledgers
        for company in ledgers(False).values():
            self.assertEqual(20000, company.earnings)
            for changed in (replace(company, closing_cash=26700), replace(company, closing_notes=(400, 500)),
                            replace(company, manager_payment=company.manager_payment+1)):
                with self.assertRaisesRegex(ValueError, "Reconcile"):
                    changed.reconcile()

    def test_wrong_labels_totals_and_recipients_cannot_pass_on_matching_numbers(self):
        from partnership_reference_2025 import check_table, tables
        for ordinary in (True, False):
            specs = list(tables("north", False, ordinary))
            self.assertEqual(len(specs), 11)
            self.assertEqual(sum(len(rows) for _, _, rows in specs), 56 if ordinary else 58)
        page = ["Firm", "Recipient", "Item Amount (USD)", "Gross 18,000", "Deductions 6,000",
                "Supporting statement · Form 1065 · 2025 1 of 1"]
        def verify(lines):
            check_table(lines, "ActivityAJ-01", ["Firm", "Recipient"], [("Gross", 18000), ("Deductions", 6000)])
        verify(page)
        for bad in ([*page[:3], "Gross 6,000", "Deductions 18,000", page[-1]],
                    [*page[:-1], page[4], page[-1]], ["Firm", "Different person", *page[2:]],
                    [*page[:3], "Gross 18,001", *page[4:]]):
            with self.assertRaisesRegex(ValueError, "ActivityAJ"):
                verify(bad)


class HouseholdComparison(unittest.TestCase):
    def setUp(self):
        from verify_household_2025 import check_fields
        self.check = check_fields
        self.expected = {3033: "5595550101", "f1_61": 5500, "c1_10": "/1", "c1_4[1]": None}
        self.fields = {"Page 3 - 3033": {"/V": "5595550101"}, "Form.f1_61[0]": {"/V": "5500"},
                       "Form.c1_10[0]": {"/FT": "/Btn", "/V": "/1"},
                       "Form.c1_4[1]": {"/FT": "/Btn", "/V": "/Off"}}

    def test_external_reference_can_reject_a_shared_expectation(self):
        self.assertEqual(3, self.check(self.fields, self.expected, "sample", {"f1_61": 5500}))
        for changed in [{"f1_61": 5501}, {"missing": 0}]:
            with self.subTest(changed=changed), self.assertRaisesRegex(ValueError, "OpenTaxSolver"):
                self.check(self.fields, self.expected, "sample", changed)

    def test_six_return_comparison_needs_the_complete_numbered_originals(self):
        from verify_household_2025 import delivery_files
        children = ["1040", "S1", "S2", "E", "SE-primary", "SE-spouse", "8812", "8995", "4562-A", "4562-B"]
        us = [f"Federal/{i:03}-{name}.pdf" for i, name in enumerate(children, 1)]
        state = ["California/001-CA540.pdf", "California/002-CAAdj.pdf"]
        copies = [item.replace("Federal/", "Federal-Copy/") for item in us]
        full = us + state + copies + ["START.txt"]
        self.assertEqual("Federal/006-SE-spouse.pdf", delivery_files("home", False, full)["SE-spouse"])
        for wrong in [full[:-1], full[:-2]+["START.txt"], us+state+["START.txt"], full+[full[0]], full[1:]]:
            with self.assertRaisesRegex(ValueError, "saved return set"):
                delivery_files("home", False, wrong)
        for who, allocated in [("north", False), ("home", True)]:
            with self.assertRaisesRegex(ValueError, "saved return set"):
                delivery_files(who, allocated, full)

    def test_reference_rejects_unpinned_input_before_compilation(self):
        from household_reference_2025 import prepare
        with self.assertRaisesRegex(ValueError, "pinned"):
            prepare(Path(__file__))

    def test_schedule_se_requires_exact_cents_and_joint_totals(self):
        from decimal import Decimal as D
        from household_reference_2025 import schedule_se
        first = dict(L10=D("1717.71"), L11=D("401.72"), L12=D("2119.43"), L13=D("1059.72"))
        other = dict(L10=D("1603.20"), L11=D("374.94"), L12=D("1978.14"), L13=D("989.07"))
        self.assertEqual(([2120, 1978], [1060, 989]), schedule_se([first, other], False))
        for a, b in [({**first, "L10": D("1717.72")}, other),
                     (first, {**other, "L12": D("1978.01")}),
                     (first, {**other, "L13": D("988.60")}),
                     (first, {**other, "L11": D("375.51")})]:
            with self.subTest(a=a, b=b), self.assertRaises(ValueError):
                schedule_se([a, b], False)

    def test_blank_or_off_is_not_an_answer(self):
        self.fields["Form.extra[0]"] = {"/V": ""}
        self.assertEqual(3, self.check(self.fields, self.expected, "sample"))

    def test_unexpected_checks_and_changed_answers_have_redacted_errors(self):
        self.fields["Form.c1_4[1]"]["/V"] = "/2"
        self.fields["Form.f1_61[0]"]["/V"] = "6399"
        del self.fields["Page 3 - 3033"]
        with self.assertRaises(ValueError) as error:
            self.check(self.fields, self.expected, "sample")
        self.assertEqual("sample unexpected ['c1_4[1]'], missing ['3033'], changed ['f1_61']", str(error.exception))

    def test_duplicate_suffix_or_text_off_cannot_hide_an_extra_answer(self):
        for key, value in [("Other.f1_61[0]", "5500"), ("Form.extra[0]", "/Off")]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.check({**self.fields, key: {"/FT": "/Tx", "/V": value}}, self.expected, "sample")


class AnnualPrintOrder(unittest.TestCase):
    def setUp(self):
        self.profile = json.loads(Path(__file__).with_name("return-forms").joinpath("2025.json").read_text("utf-8"))
        self.rules = self.profile["PersonalAssembly"]

    def test_reviewed_edition(self):
        rules = validate(self.profile)
        self.assertEqual(rules["year"], 2025)
        self.assertEqual(rules["federalCopyExceptions"], ["A", "B"])
        self.assertEqual(rules["stateOnlyItemization"], "A")
        self.assertEqual({row["kind"]: row["keep"] for row in rules["federal"]+rules["state"] if "keep" in row},
                         {"CA3801": [3, 4], "EIC": [2], "8888": [2, 3]})

    def test_installments_require_current_dates_and_complete_shares(self):
        import copy
        rules = self.rules["installments"]
        self.assertEqual([25, 25, 25, 25], rules["federal"]["shares"])
        self.assertEqual([30, 40, 0, 30], rules["california"]["shares"])
        self.assertEqual("2025-06-16", rules["due"][1])
        for section, key, value in [
                ("", "method", "next"), ("", "priorYear", 2023), ("", "due", ["2025-04-15"]*4),
                ("", "due", [*rules["due"][:3], "2025-12-31"]),
                ("", "due", ["2025-02-30", *rules["due"][1:]]),
                ("federal", "minimum", False), ("federal", "highPercent", 99),
                ("federal", "shares", [25, 25, 25, 24]), ("federal", "penaltyLine", "balance"),
                ("california", "currentPercent", 101), ("california", "currentOnlyAgi", 100),
                ("california", "shares", [30, 40, -1, 31])]:
            candidate = copy.deepcopy(self.profile)
            policy = candidate["PersonalAssembly"]["installments"]
            (policy[section] if section else policy)[key] = value
            with self.subTest(section=section, key=key), self.assertRaises(ValueError):
                validate(candidate)

    def test_surtax_routing_and_same_type_swaps(self):
        import copy
        for kind, key, other in [("8959", "8", "14"), ("8959", "18", "24"), ("8960", "4a", "4b"),
                                 ("8960", "16", "17"), ("S2", "11", "12"), ("1040", "23", "25c")]:
            candidate = copy.deepcopy(self.profile)
            fields = candidate["Fields"][kind]
            fields[key], fields[other] = fields[other], fields[key]
            with self.subTest(kind=kind, key=key), self.assertRaises(ValueError):
                validate(candidate)
        self.rules["surtaxes"]["additionalLines"].reverse()
        with self.assertRaises(ValueError):
            validate(self.profile)

    def test_social_security_method_rate_and_binding(self):
        import copy
        for key, bad in [("method", "new"), ("employeeBps", 0), ("employeeBps", 10000),
                         ("employeeBps", True), ("employeeBps", 6.2)]:
            draft = copy.deepcopy(self.profile)
            draft["PersonalAssembly"]["socialSecurity"][key] = bad
            with self.subTest(key=key, bad=bad), self.assertRaises(ValueError):
                validate(draft)
        self.profile["SocialSecurityFields"]["S3"]["10"] = [1, 26]
        with self.assertRaises(ValueError):
            validate(self.profile)

    def test_printed_columns_reject_same_type_swaps(self):
        from return_form_layout import load, verify_boxes
        child = "DependentFields"
        self.assertEqual(42, sum(map(len, load(2025, child).values())))
        for section, form, first, other in [
                (child, "1040", "disabled0", "student0"), (child, "1040", "ctc0", "ctc1"),
                (child, "EIC", "birth00", "birth01"), (child, "CA540", "ssn0", "ssn1"),
                ("ServicePaymentFields", "1065", "M2_7label", "M2_7"),
                ("ServicePaymentFields", "CA568", "4ad", "4cd"),
                ("ServicePaymentFields", "CAK1", "4ad", "4cd"),
                ("AnnualTaxFields", "CA568", "K18cc", "K18cd"),
                ("AnnualTaxFields", "CAK1", "18cc", "18cd"),
                ("PassiveAllocationFields", "CA3801", "VIII2n", "VIII3n"),
                ("PassiveAllocationFields", "CA3801", "VII3c", "VII4c"),
                ("PassiveAllocationFields", "8582", "VIII3b", "VIII4b"),
                ("PassiveAllocationFields", "8582", "VII4n", "VII4s"),
                ("PassiveAdjustmentFields", "CAAdj", "I5C", "I27C"),
                ("PassiveAdjustmentFields", "CAAdj", "I5B", "I5C"),
                ("PassiveAdjustmentFields", "CAAdj", "I10B", "I10C"),
                ("PassiveAdjustmentFields", "CAAdj", "I27B", "I27C"),
                ("MemberReceiptFields", "CAK1", "20cFed", "20cCA")]:
            centres = load(2025, section)
            fields = self.profile[section][form]
            addresses = {key: tuple(entry[:2]) for key, entry in fields.items()}
            widgets = {addresses[key]: (key, {"/Rect": [x-1, 791-y, x+1, 793-y]})
                       for key, (_, x, y) in centres[form].items()}
            verify_boxes(form, addresses, widgets, centres[form])
            addresses[first], addresses[other] = addresses[other], addresses[first]
            with self.subTest(form=form, key=first), self.assertRaises(ValueError):
                verify_boxes(form, addresses, widgets, centres[form])

    def test_passive_rows_need_both_parts_and_both_jurisdictions(self):
        import copy
        for n in [0, 3, 4, 6, True, 5.0]:
            draft = copy.deepcopy(self.profile)
            draft["PassiveAllocationRows"] = n
            with self.subTest(n=n), self.assertRaises(ValueError):
                validate(draft)
        for kind in ["8582", "CA3801"]:
            draft = copy.deepcopy(self.profile)
            del draft["PassiveAllocationFields"][kind]["VIII4c"]
            with self.subTest(kind=kind), self.assertRaises(ValueError):
                validate(draft)

    def test_qualifying_child_scope_and_bindings(self):
        import copy
        for key, value in [("slots", 3), ("creditUnder", 20), ("eicSkipUnder", 16),
                           ("studentMonths", 13), ("disabilityMonths", True), ("residenceFloor", 6),
                           ("method", "later")]:
            draft = copy.deepcopy(self.profile)
            draft["PersonalAssembly"]["dependents"][key] = value
            with self.subTest(key=key), self.assertRaises(ValueError):
                validate(draft)
        for form, key, value in [("1040", "student0", [1, 70]), ("1040", "disabled1", [1, 71, "1"]),
                                 ("EIC", "birth02", [3, 10]), ("CA540", "ssn1", [2, 8, "1"])]:
            draft = copy.deepcopy(self.profile)
            draft["DependentFields"][form][key] = value
            with self.subTest(key=key), self.assertRaises(ValueError):
                validate(draft)

    def test_residence_and_credit_edition(self):
        import copy
        for change in ({"priorYear": 2025}, {"method": "untested"}, {"state": "MA"}):
            draft = copy.deepcopy(self.profile)
            draft["PersonalAssembly"]["residence"].update(change)
            with self.assertRaises(ValueError):
                validate(draft)
        for key, bad in (("credit", 0), ("separateHomes", 130), ("maximumAgi", 100)):
            draft = copy.deepcopy(self.profile)
            draft["PersonalAssembly"]["residence"]["renter"]["joint"][key] = bad
            with self.assertRaises(ValueError):
                validate(draft)
        self.profile["FilingFields"]["CA540"]["physicalCity"] = [1, 29]
        with self.assertRaises(ValueError):
            validate(self.profile)

    def test_business_edition(self):
        rules = validate(self.profile, business=True)
        self.assertEqual([r["pages"] for r in rules["state"]], [7, 4])
        self.assertEqual(rules["federal"][2]["keep"], [2])
        self.assertTrue(rules["federal"][3]["populatedOnly"])
        self.assertNotIn("federalCopyExceptions", rules)
        delivery = rules["partnershipFiling"]
        self.assertEqual((delivery["requiredReturns"], delivery["maxPaperPartners"]), (10, 100))
        self.assertEqual(delivery["k1Print"], "10-point Helvetica Light Standard")
        self.assertEqual(delivery["federal"][-1], "Ogden, UT 84201-0011")
        self.assertEqual(delivery["withPayment"][-1], "Sacramento, CA 94257-0501")
        self.assertEqual(delivery["withoutPayment"][-1], "Sacramento, CA 94257-0500")

    def test_partnership_count_requires_each_federal_category_once_and_current_authority(self):
        from copy import deepcopy
        rule = self.profile["BusinessAssembly"]["partnershipFiling"]["count"]
        for key, bad in (("method", "guess"), ("categories", rule["categories"][:-1]),
                         ("categories", rule["categories"] + ["information"]),
                         ("regulation", rule["regulation"].replace("2025", "2024"))):
            with self.subTest(key=key):
                draft = deepcopy(self.profile)
                draft["BusinessAssembly"]["partnershipFiling"]["count"][key] = bad
                with self.assertRaisesRegex(ValueError, "federal return count"):
                    validate(draft, True)

    def test_original_partnership_calendar_and_charge_line(self):
        from copy import deepcopy
        calendar = self.profile["BusinessAssembly"]["partnershipFiling"]["calendar"]
        self.assertEqual([calendar[k] for k in ("regular", "federalExtended", "californiaExtended")],
                         ["2026-03-16", "2026-09-15", "2026-10-15"])
        for key, bad in (("method", "guess"), ("regular", "2025-03-16"),
                         ("federalExtended", "2026-03-16"), ("californiaExtended", "2026-09-31"),
                         ("federal", "https://www.irs.gov/pub/irs-prior/i1065--2024.pdf#page=30"),
                         ("california", "https://www.ftb.ca.gov.example.com")):
            with self.subTest(key=key):
                draft = deepcopy(self.profile)
                draft["BusinessAssembly"]["partnershipFiling"]["calendar"][key] = bad
                with self.assertRaises(ValueError):
                    validate(draft, True)
        self.profile["Payments"]["business"][0]["charges"] = "21"
        with self.assertRaises(ValueError):
            validate(self.profile, True)

    def test_partnership_delivery_binds_edition_and_payment_methods(self):
        from copy import deepcopy
        for key, bad in (("instructions", "https://www.irs.gov/pub/irs-prior/i1065--2024.pdf#page=5"),
                         ("waiver", "https://example.com"), ("maxPaperPartners", 0), ("requiredReturns", True),
                         ("k1Print", " "), ("paperEntry", None),
                         ("paperEntry", dict(self.profile["BusinessAssembly"]["partnershipFiling"]["paperEntry"],
                                             postscript="Helvetica")),
                         ("paperEntry", dict(self.profile["BusinessAssembly"]["partnershipFiling"]["paperEntry"],
                                             points=9)),
                         ("withPayment", self.profile["BusinessAssembly"]["partnershipFiling"]["withoutPayment"])):
            with self.subTest(key=key):
                draft = deepcopy(self.profile)
                draft["BusinessAssembly"]["partnershipFiling"][key] = bad
                with self.assertRaises(ValueError):
                    validate(draft, True)
        self.profile["Payments"]["business"][0]["mail"] = "paper"
        with self.assertRaises(ValueError):
            validate(self.profile, True)

    def test_member_capital_adjustment_is_edition_specific(self):
        rules = self.profile["BusinessAssembly"]["servicePayments"]
        rules["federalDecrease"] = "M2_6a"
        with self.assertRaises(ValueError):
            validate(self.profile, True)

    def test_resident_annual_adjustment_cannot_use_the_source_column(self):
        self.profile["BusinessAssembly"]["annualTax"]["knownResidentsOnly"] = False
        with self.assertRaises(ValueError):
            validate(self.profile, True)

    def test_annual_tax_requires_loss_interests(self):
        self.profile["BusinessAssembly"]["annualTax"]["method"] = "fixed-profit-shares-v1"
        with self.assertRaisesRegex(ValueError, "annual tax"):
            validate(self.profile, True)

    def test_expense_cannot_follow_the_ordinary_loss(self):
        steps = self.profile["PersonalAssembly"]["partnershipLoss"]["steps"]
        steps[2], steps[3] = steps[3], steps[2]
        with self.assertRaisesRegex(ValueError, "outside basis"):
            validate(self.profile, False)

    def test_company_activity_lists_are_separate_and_pinned(self):
        policy = self.profile["BusinessAssembly"]["activityCodes"]
        lists = validate(self.profile, True)["activityCodes"]["labels"]
        self.assertEqual(lists["common"]["561720"], "Janitorial Services")
        self.assertEqual(lists["federal"]["456130"], lists["california"]["445130"])
        for invalid in ("541611", "455219", "123456"):
            self.assertFalse(any(invalid in codes for codes in lists.values()))
        for field, value in [("sha256", "0"*64), ("irs", ""), ("ftb", ""), ("federal", 399), ("california", 405)]:
            with self.subTest(field=field):
                old, policy[field] = policy[field], value
                with self.assertRaisesRegex(ValueError, "activity code"):
                    validate(self.profile, True)
                policy[field] = old

    def test_cash_method_uses_loss_percentages_and_current_nonfarm_rule(self):
        cash = self.profile["BusinessAssembly"]["cashLoss"]
        self.assertEqual(cash["limitBasisPoints"], 3500)
        for key, value in [("method", "prior"), ("lossPercent", ["J0", "J1"]), ("lossPercent", ["J2", "J5"]),
                           ("limitBasisPoints", True), ("limitBasisPoints", 0), ("limitBasisPoints", 10000),
                           ("instructions", "https://www.irs.gov/pub/irs-prior/i1065--2024.pdf#page=7"),
                           ("regulation", ""), ("management", "")]:
            with self.subTest(key=key, value=value):
                original = cash[key]
                cash[key] = value
                with self.assertRaisesRegex(ValueError, "cash method"):
                    validate(self.profile, True)
                cash[key] = original

    def test_schedule_k1_item_c_is_distinct_from_company_and_member(self):
        rules = self.profile["BusinessAssembly"]["filingCenter"]
        self.assertEqual(rules["paper"], "Ogden, UT")
        for key, value in [("state", "MA"), ("field", "company"), ("electronic", "submitted"),
                           ("instructions", "https://example.org/"), ("paper", "e-file")]:
            with self.subTest(key=key):
                original = rules[key]
                rules[key] = value
                with self.assertRaisesRegex(ValueError, "filing center"):
                    validate(self.profile, True)
                rules[key] = original
        self.profile["FilingFields"]["K1"]["center"] = [1, 8]
        with self.assertRaisesRegex(ValueError, "filing center"):
            validate(self.profile, True)

    def test_usps_routes_match_the_reviewed_agency_destinations(self):
        us, ca = self.profile["PersonalAssembly"]["postal"]["forms"]
        self.assertEqual(us["withoutPayment"], ["Department of the Treasury", "Internal Revenue Service", "Ogden, UT 84201-0002"])
        self.assertEqual(us["withPayment"], ["Internal Revenue Service", "P.O. Box 931000", "Louisville, KY 40293-1000"])
        self.assertEqual(ca["withoutPayment"], ["Franchise Tax Board", "PO Box 942840", "Sacramento, CA 94240-0001"])
        self.assertEqual(ca["withPayment"], ["Franchise Tax Board", "PO Box 942867", "Sacramento, CA 94267-0001"])
        for group, expected in (("PersonalAssembly", (2, 6)), ("BusinessAssembly", (1, 3))):
            plan = self.profile[group]["prepared"]
            self.assertEqual(tuple(plan[region]["signaturePage"] for region in ("federal", "california")), expected)

    def test_resident_interest_and_payment_edition(self):
        from copy import deepcopy
        late = self.profile["Payments"]["personal"][1]["late"]
        self.assertEqual((late["paymentDate"], late["extended"]), ("2026-04-15", "2026-10-15"))
        for key, bad in (("line", "113"), ("credit", "99"), ("refund", "114"),
                         ("paymentDate", "2025-04-15"), ("extended", "2026-04-15"),
                         ("paymentDate", "2026-04-31"), ("method", "other")):
            with self.subTest(key=key):
                draft = deepcopy(self.profile)
                draft["Payments"]["personal"][1]["late"][key] = bad
                with self.assertRaises(ValueError):
                    validate(draft, False)

    def test_rejects_unsupported_postal_terms(self):
        rule = self.profile["PersonalAssembly"]["postal"]["forms"][1]
        for key, value in [("route","enclosure"), ("line","37"), ("withCheck","efile"),
                           ("source","https://www.ftb.ca.gov.example.org/"),
                           ("instructions","https://www.ftb.ca.gov/forms/2024/"), ("withPayment",rule["withoutPayment"])]:
            with self.subTest(key=key):
                original = rule[key]
                rule[key] = value
                with self.assertRaisesRegex(ValueError, "postal"):
                    validate(self.profile, False)
                rule[key] = original

    def test_active_loss_placement_and_schedule_se_stop_are_reviewed_together(self):
        rules = self.profile["PersonalAssembly"]["partnershipLoss"]["nonpassive"]
        for key, value in (("method","partial"), ("scheduleELoss","g"), ("seStop","12")):
            with self.subTest(key=key):
                original = rules[key]
                rules[key] = value
                with self.assertRaisesRegex(ValueError, "outside basis"):
                    validate(self.profile, False)
                rules[key] = original

    def test_private_deposits_need_a_known_method_and_separate_federal_copy(self):
        for section, key, value in (("deposit", "editable", "always"), ("prepared", "federalCopyFolder", "federal"),
                                    ("prepared", "federalCopyFolder", "../copies")):
            draft = json.loads(json.dumps(self.profile))
            draft["PersonalAssembly"][section][key] = value
            with self.assertRaisesRegex(ValueError, "private original"):
                validate(draft, False)

    def test_member_match_cannot_swap_earnings_or_the_california_adjustment(self):
        for key, wrong in (("method", "unknown"), ("earnings", "14c"), ("adjustment", "1d"), ("scheduleE", "h"),
                           ("capital", "4a"), ("statement", "ActivityAJ"), ("receipts", "StatementA")):
            draft = json.loads(json.dumps(self.profile))
            draft["PersonalAssembly"]["memberMatch"][key] = wrong
            with self.assertRaisesRegex(ValueError, "member match"):
                validate(draft, False)

    def test_member_filing_requires_current_sources_and_household_destination(self):
        for key, value in (("method", ""), ("statement", "CA568"), ("california", "2024"), ("federal", "2024")):
            draft = json.loads(json.dumps(self.profile))
            draft["PersonalAssembly"]["memberFiling"][key] = value
            with self.assertRaisesRegex(ValueError, "member filing"):
                validate(draft, False)

    def test_member_cash_review_requires_separate_debt_capital_and_distribution_fields(self):
        for key, value in (("method", "unknown"), ("debtCode", "F"), ("cashCodes", ["D"]),
                           ("contributed", "L1"), ("withdrawn", "L6"), ("stateTotals", ["19dCA"]),
                           ("slots", [["code19", "amount19"]]), ("recourse", ["D5", "D4"])):
            draft = json.loads(json.dumps(self.profile))
            draft["PersonalAssembly"]["memberMatch"]["distributions"][key] = value
            with self.assertRaisesRegex(ValueError, "member match"):
                validate(draft, False)

    def test_household_must_use_the_same_box_as_the_llc(self):
        draft = json.loads(json.dumps(self.profile))
        draft["BusinessAssembly"]["annualTax"]["memberExpense"] = "18cc"
        with self.assertRaisesRegex(ValueError, "member match"):
            validate(draft, False)

    def test_saved_sets_require_reviewed_comparison_for_each_edition(self):
        for business, section in [(False, "PersonalAssembly"), (True, "BusinessAssembly")]:
            for method in (None, "filename"):
                draft = json.loads(json.dumps(self.profile))
                draft[section]["prepared"]["savedCheck"] = method
                with self.assertRaisesRegex(ValueError, "saved return comparison"):
                    validate(draft, business)

    def test_filled_packages_select_a_signature_page_on_the_right_main_form(self):
        for group in ("BusinessAssembly", "PersonalAssembly"):
            for scope in ("federal", "california"):
                sign = self.profile[group]["prepared"][scope]
                for key, wrong in (("signaturePage", 0), ("signaturePage", 20), ("form", "K1")):
                    with self.subTest(group=group, scope=scope, invalid=wrong):
                        old, sign[key] = sign[key], wrong
                        with self.assertRaisesRegex(ValueError, "signature page"):
                            validate(self.profile, group == "BusinessAssembly")
                        sign[key] = old

    def test_originals_check_tax_year_and_return_family(self):
        for group in ("BusinessAssembly", "PersonalAssembly"):
            for region in ("US", "CA"):
                with self.subTest(group=group, region=region):
                    pair = self.profile[group]["originals"]
                    old = pair[region]
                    pair[region] = old.replace("2025", "2026")
                    with self.assertRaisesRegex(ValueError, "original form instructions"):
                        validate(self.profile, group == "BusinessAssembly")
                    pair[region] = old

    def test_member_delivery_is_bound_to_the_edition_and_notice_layout(self):
        delivery = self.profile["BusinessAssembly"]["memberDelivery"]
        self.assertEqual(30, delivery["notifyDays"])
        for key, value in (("exception", delivery["exception"].replace("2025", "2026")),
                           ("federal", delivery["california"]), ("notifyDays", 0),
                           ("electionText", []), ("electionText", ["<script>"])):
            with self.subTest(key=key):
                old, delivery[key] = delivery[key], value
                with self.assertRaisesRegex(ValueError, "member delivery|election notice"):
                    validate(self.profile, True)
                delivery[key] = old

    def test_member_guide_source_is_tied_to_the_edition(self):
        self.profile["BusinessAssembly"]["memberInstructions"]["california"]["source"] = "https://example.org"
        with self.assertRaisesRegex(ValueError, "instructions source"):
            validate(self.profile, True)

    def test_member_obligation_and_signer_fields_cannot_move_silently(self):
        for kind, key, value in [
            ("CA568", "phone", [3,37]), ("CA568", "email", [3,38]),
            ("K1", "obligation", [1,36,"1"]), ("K1", "codeX", [1,102]),
            ("CAK1", "memberObligation", [1,50,"Yes"])
        ]:
            with self.subTest(document=kind, field=key):
                profile = json.loads(json.dumps(self.profile))
                profile["FilingFields"][kind][key] = value
                with self.assertRaisesRegex(ValueError, "payment obligations|signer contact"):
                    validate(profile, True)

    def test_member_guide_must_cover_each_code(self):
        self.profile["BusinessAssembly"]["memberInstructions"]["federal"]["sections"].pop()
        with self.assertRaisesRegex(ValueError, "instructions topics"):
            validate(self.profile, True)

    def test_member_guide_does_not_accept_html(self):
        self.profile["BusinessAssembly"]["memberInstructions"]["federal"]["title"] = "<script>"
        with self.assertRaisesRegex(ValueError, "plain text"):
            validate(self.profile, True)

    def test_nonfarm_income_cannot_replace_net_earnings(self):
        self.profile["BusinessAssembly"]["nonfarmEarnings"]["net"] = "14c"
        with self.assertRaisesRegex(ValueError, "nonfarm earnings"):
            validate(self.profile, True)

    def test_business_wrong_year(self):
        self.profile["BusinessAssembly"]["year"] += 1
        with self.assertRaisesRegex(ValueError, "edition"):
            PrintAssembly(self.profile)

    def test_ownership_before_election(self):
        us = self.profile["BusinessAssembly"]["federal"]
        us[2], us[3] = us[3], us[2]
        with self.assertRaisesRegex(ValueError, "schedule order"):
            PrintAssembly(self.profile)

    def test_all_member_sides_required(self):
        self.profile["BusinessAssembly"]["state"][1]["keep"] = [4]
        with self.assertRaisesRegex(ValueError, "member forms"):
            PrintAssembly(self.profile)

    def test_rental_qbi_requires_approved_method_and_current_instructions(self):
        for key in ("method", "instructions"):
            copy = json.loads(json.dumps(self.profile))
            copy["PersonalAssembly"]["rentalQbi"][key] = "prior"
            with self.assertRaisesRegex(ValueError, "rental QBI"):
                PrintAssembly(copy)

    def test_supporting_statements_require_current_destinations_and_sources(self):
        for key, bad in [("method", "auto"), ("returns", ["1065", "1065"]), ("returns", ["1065", "K1"]),
                         ("federal", "prior"), ("california", "prior")]:
            with self.subTest(key=key, bad=bad):
                copy = json.loads(json.dumps(self.profile))
                copy["BusinessAssembly"]["supportingSheets"][key] = bad
                with self.assertRaisesRegex(ValueError, "supporting statement"):
                    PrintAssembly(copy)

    def test_member_business_activity_columns(self):
        for section, key, bad in (("businessActivity", "income", "14c"),
                                  ("businessActivity", "marker", "AG*"),
                                  ("businessActivity", "member", "StatementA"),
                                  ("nonfarmAllocation", "source", "unreviewed"),
                                  ("nonfarmAllocation", "method", "assume-equal"),
                                  ("unrecognizedBalances", "method", "assumed-zero"),
                                  ("unrecognizedBalances", "K1", ["net704End","net704Begin"])):
            with self.subTest(section=section, key=key):
                copy = json.loads(json.dumps(self.profile))
                copy["BusinessAssembly"][section][key] = bad
                with self.assertRaisesRegex(ValueError, "business activity|704"):
                    PrintAssembly(copy)
        for doc in ("K1", "CAK1"):
            copy = json.loads(json.dumps(self.profile))
            fields = copy["FilingFields"][doc]
            fields["net704Begin"] = fields["net704End"]
            with self.assertRaisesRegex(ValueError, "704"):
                PrintAssembly(copy)

    def test_wrong_attachment(self):
        self.profile["BusinessAssembly"]["federal"][1]["memberStatement"] = "ScheduleK-20c"
        with self.assertRaisesRegex(ValueError, "member attachment"):
            PrintAssembly(self.profile)

    def test_california_member_supplement(self):
        rules = self.profile["BusinessAssembly"]
        for key, bad in (("columns", ["20cCA"]), ("method", "net"), ("marker", "0"), ("zones", [])):
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "member receipts"):
                profile = json.loads(json.dumps(self.profile))
                profile["BusinessAssembly"]["memberReceipts"][key] = bad
                validate(profile, business=True)
        rules["state"][1].pop("memberStatement")
        with self.assertRaisesRegex(ValueError, "member attachment"):
            validate(self.profile, business=True)

    def test_california_marker_rejects_changed_actions(self):
        from types import SimpleNamespace
        from official_pdf import member_marker
        name = "Sch K-1 (568) Form - 3089"
        fmt = {"/JS": 'AFNumber_Format(0, 0, 0, 0, "", true);', "/S": "/JavaScript"}
        key = {"/JS": 'AFNumber_Keystroke(0, 0, 0, 0, "", true);', "/S": "/JavaScript"}
        for actions in ({"/F": fmt}, {"/F": fmt, "/K": key, "/V": key},
                        {"/F": key, "/K": fmt}, {"/F": fmt, "/K": {**key, "/JS": "changed"}}):
            obj = {"/AA": actions, "/T": name, "/MaxLen": 12, "/FT": "/Tx"}
            field = SimpleNamespace(indirect_reference=SimpleNamespace(get_object=lambda: obj))
            with self.subTest(actions=actions), self.assertRaisesRegex(ValueError, "FTB supplemental"):
                member_marker(field, {}, name)

    def test_wrong_statement_destination(self):
        rules = self.profile["BusinessAssembly"]
        rules["federalStatements"], rules["stateStatements"] = rules["stateStatements"], rules["federalStatements"]
        with self.assertRaisesRegex(ValueError, "return statements"):
            PrintAssembly(self.profile)

    def test_minimum_tax_method_and_rates(self):
        for name, value in (("phaseoutBps", -1), ("highBps", 2500), ("lowBps", 0.26), ("firstBand", 0)):
            with self.subTest(name=name), self.assertRaises(ValueError):
                profile = json.loads(json.dumps(self.profile))
                profile["PersonalAssembly"]["minimumTax"]["federal"][name] = value
                validate(profile)
        self.rules["minimumTax"]["method"] = "later-year"
        with self.assertRaises(ValueError):
            validate(self.profile)

    def test_schedule_p_activity_lines(self):
        links = self.rules["minimumTax"]["california"]["businessExclusion"]
        for key in links:
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "Schedule P business"):
                profile = json.loads(json.dumps(self.profile))
                profile["PersonalAssembly"]["minimumTax"]["california"]["businessExclusion"][key] = "future"
                validate(profile)

    def test_minimum_tax_destination(self):
        self.profile["MinimumTaxFields"]["CAP"]["26"] = [2, 7]
        with self.assertRaises(ValueError):
            validate(self.profile)

    def test_care_bands_and_form_capacity(self):
        for key, bad in (("providerLimit", 3), ("fundRows", 7), ("method", "future"),
                         ("creditPercent", [[60000, 12], [40000, 20], [None, 20]]),
                         ("californiaPercent", [[None, 43]]), ("benefitLimit", 0)):
            with self.subTest(key=key), self.assertRaises(ValueError):
                copy = json.loads(json.dumps(self.profile))
                copy["PersonalAssembly"]["dependentCare"][key] = bad
                validate(copy)

    def test_care_requires_schedule_p_limit(self):
        del self.profile["CareFields"]["CAP"]["III5b"]
        with self.assertRaises(ValueError):
            validate(self.profile)

    def test_missing_deposit_account(self):
        self.rules["deposit"]["california"]["count"] += 1
        with self.assertRaisesRegex(ValueError, "direct deposit fields"):
            PrintAssembly(self.profile)

    def test_duplicate_deposit_fields(self):
        fields = self.profile["DepositFields"]["8888"]
        fields["route1"] = fields["route2"]
        with self.assertRaisesRegex(ValueError, "direct deposit fields"):
            validate(self.profile)

    def test_bad_deposit_limits(self):
        self.rules["deposit"]["routingRanges"][0] = [12, 1]
        with self.assertRaisesRegex(ValueError, "deposit limits"):
            validate(self.profile)

    def test_split_requires_a_complete_copy(self):
        self.rules["federalCopyExceptions"].append("8888")
        with self.assertRaisesRegex(ValueError, "split deposit"):
            validate(self.profile)

    def test_different_year(self):
        self.rules["year"] += 1
        with self.assertRaisesRegex(ValueError, "edition"):
            validate(self.profile)

    def test_bad_sort_including_alphanumeric_sequence(self):
        us = self.rules["federal"]
        us[1], us[2] = us[2], us[1]
        with self.assertRaisesRegex(ValueError, "order"):
            validate(self.profile)

    def test_missing_form(self):
        with self.assertRaisesRegex(ValueError, "Missing print templates"):
            PrintAssembly(self.profile).finish()

    def test_no_loss_of_main_return_sides(self):
        self.rules["state"][0]["keep"] = [6]
        with self.assertRaisesRegex(ValueError, "Every main return"):
            validate(self.profile)

    def test_no_double_counting(self):
        self.rules["federal"].append(self.rules["federal"][-1])
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            validate(self.profile)

    def test_copy_exception_cannot_reference_state_form(self):
        self.rules["federalCopyExceptions"].append("CAAdj")
        with self.assertRaisesRegex(ValueError, "attachment rule"):
            validate(self.profile)

    def test_unknown_line(self):
        self.rules["lineLabels"]["S1A"]["missing"] = "14"
        with self.assertRaisesRegex(ValueError, "line labels"):
            validate(self.profile)


if __name__ == "__main__":
    unittest.main()
