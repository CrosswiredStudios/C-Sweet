"""2025 linked LLC fixtures. Compare the final statement tables to synthetic books.

Keep the cash, contract, note and recipient facts independent of the C-Sweet
form profiles and PDF writer. The review scope is in finance-annual-rules.md.
"""
from dataclasses import dataclass
from io import BytesIO

from pypdf import PdfReader


@dataclass(frozen=True)
class Books:
    rent: int
    manager_payment: int
    opening_cash: int = 11000
    closing_cash: int = 26800
    contributions: int = 2000
    draws: int = 6000
    proceeds: int = 30000
    license: int = 200
    annual_tax: int = 800
    opening_notes: tuple = (400, 600)
    closing_notes: tuple = (300, 500)

    @property
    def earnings(self):
        # Independently recover income from the two bank balances and
        # financing flows. The guaranteed service payment is an expense.
        principal_paid = sum(self.opening_notes) - sum(self.closing_notes)
        return self.closing_cash - self.opening_cash + self.draws - self.contributions + principal_paid

    def reconcile(self):
        outflows = self.license + self.annual_tax + self.rent + self.manager_payment
        if self.proceeds - outflows != self.earnings:
            raise ValueError("Reconcile cash, debt, partner transfers and operating expenses")


def ledgers(ordinary):
    books = {"north": Books(9000, 0), "south": Books(9000, 0)} if ordinary else {
        "north": Books(6000, 3000), "south": Books(7000, 2000)}
    for ledger in books.values():
        ledger.reconcile()
    return books


def portion(value, percentage):
    dollars, cents = divmod(value * percentage, 100)
    if cents:
        raise ValueError("This fixture requires exact whole-dollar shares")
    return dollars


def tables(who, allocated, ordinary):
    ledger = ledgers(ordinary)[who]
    south = who == "south"
    company = "Example LLC 2" if south else "Example LLC 1"
    ein = "12-3456781" if south else "12-3456780"
    sos = "202500001231" if south else "202500001230"
    manager = "Other Example · ID 234567890" if south and not allocated else "Test A O'Neil · ID 123456789"
    other = "Other Partner · ID " + ("567890121" if south else "567890120")
    company_id = f"Partnership · {company} · EIN {ein}"
    state_id = f"LLC · {company} · EIN {ein}"

    # One ordinary trade with no property or wages. Use the agreement for
    # code AJ even when the independently supplied nonfarm share differs.
    for number, percent, name in ((0, 100, ""), (1, 60, manager), (2, 40, other)):
        gross = portion(ledger.proceeds, percent)
        income = portion(ledger.earnings, percent)
        services = ledger.manager_payment if number < 2 else 0
        suffix = f"-{number:02}"
        identity = [company_id] + (["Partner · " + name] if name else [])
        qbi = [("Ordinary business income (loss)", income)]
        qbi.extend((item, 0) for item in (
            "Rental income (loss)", "Royalty income (loss)", "Section 1231 gain (loss)",
            "Other income (loss)", "Section 179 deduction", "Other deductions", "W-2 wages",
            "UBIA of qualified property", "Qualified REIT dividends"))
        yield ("StatementA" + suffix if number else "ScheduleK-20c"), identity, qbi
        aj = [("Aggregate business gross income or gain", gross),
              ("Aggregate business deductions", gross - income),
              ("Ordinary business income (loss) · " + ("Box 1" if number else "Line 23"), income)]
        if services:
            line = "Box 4c" if number else "Line 10"
            aj.append((f"Guaranteed payments · {line} (reference only)", services))
        yield ("ActivityAJ" + suffix if number else "ScheduleK-AJ"), identity, aj
        if not number:
            continue
        # The guarantee agreements separately cover 60% and 40% of each
        # note in this example. Do not infer obligations from capital or debt.
        party, guaranteed = ("Member", 60) if number == 1 else ("Related person", 40)
        a, b = [portion(value, guaranteed) for value in ledger.closing_notes]
        yield "ObligationX" + suffix, identity, [
            (party + " · Guarantee · Note A", a), (party + " · Guarantee · Note B", b),
            ("Aggregate ending balance", a+b)]
        yield "CAReceipts" + suffix, [state_id, "Member · " + name], [
            ("Annual LLC tax · nondeductible expense", portion(ledger.annual_tax, percent)),
            ("Gross receipts less returns and allowances", gross),
            ("Business income apportioned to EZ, LAMBRA, MEA, TTA", 0),
            ("Business capital gain or loss included above", 0)]
    yield "CA568-B21", [company, f"FEIN {ein} · California SOS {sos}"], [
        ("Rent", ledger.rent), ("Taxes and licenses", ledger.license),
        ("Total other deductions", ledger.rent + ledger.license)]


def check_table(lines, doc, identity, rows):
    state = doc.startswith("CA")
    footer = f"Supporting statement · Form {568 if state else 1065} · 2025 1 of 1"
    header = "Item Amount (USD)"
    if lines.count(header) != 1 or any(lines.count(entry) != 1 for entry in identity):
        raise ValueError(f"Check {doc} recipient, LLC and table header")
    fmt = ",.2f" if doc.startswith("CAReceipts") else ",d"
    expected = [f"{label} {value:{fmt}}" for label, value in rows]
    if lines[lines.index(header)+1:] != expected + [footer]:
        raise ValueError(f"Check {doc} row labels, amounts, totals and footer")


def check_statements(pdfs, files, who, allocated, ordinary):
    count = 0
    for doc, identity, rows in tables(who, allocated, ordinary):
        reader = PdfReader(BytesIO(pdfs.read(files[doc])), strict=True)
        if len(reader.pages) != 1:
            raise ValueError(f"Unexpected page count for {doc}")
        lines = [" ".join(line.split()) for line in reader.pages[0].extract_text().splitlines() if line.strip()]
        check_table(lines, doc, identity, rows)
        count += len(rows)
    return count
