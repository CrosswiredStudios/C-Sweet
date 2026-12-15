"""Independent 2025 regular-payment examples. Keep these constants outside the annual rules."""
from collections import Counter
from fractions import Fraction
from math import ceil
import json
from pathlib import Path
import random
import subprocess


# Run the checked-in calculation module only. Never execute a script supplied in a return.
DRIVER = """
const {rules,cases}=JSON.parse(require("node:fs").readFileSync(0,"utf8"));
const results=cases.map(([state,agi,tax,wh,prior,payments,extension])=>{
    const paid=payments.reduce((sum,v)=>sum+v,0);
    const data={assembly:{year:2025,installments:rules},
        lines:{"1040":{"11a":agi,"22":tax,"24":tax,"25d":wh,"26":paid,"31":extension,"32":extension},
               CA540:{"17":agi,"48":tax,"64":tax,"71":wh,"72":paid+extension}},
        prepayments:{Federal:paid,Estimates:paid,Applied:0,Extension:extension,FederalExtension:extension}};
    const result=Installments.evaluate(data,state?"california":"federal",prior,payments);
    return [result.reason,result.rows.map(x=>x.gap)];
});
console.log(JSON.stringify(results));
"""


def sample(rng, california):
    pick = rng.choice
    agi = pick([75000, 150000, 150001, 999999, 1000000, 1000001])
    tax = pick([1200, 4500, 10050, 15933, 43711, 91231])
    withholding = tax - pick([499, 500, 999, 1000, tax, rng.randrange(tax)])
    previous = pick([0, tax, 500, rng.randrange(25000)])
    old_wh = pick([0, max(previous - 499, 0), max(previous - 500, 0), previous])
    income = pick([0, 149999, 150000, 150001, 800000])
    payments = [rng.randrange(tax // 4) if rng.randrange(2) else 0 for _ in range(5)]
    prior = dict(agi=income, tax=previous, withheld=old_wh)
    return california, agi, tax, withholding, prior, payments, rng.randrange(tax)


def expected(case):
    ca, agi, tax, withheld, prior, payments, _extension = case
    if tax - withheld < (500 if ca else 1000):
        return ["threshold", []]
    if prior["tax"] == 0 or (ca and prior["tax"] - prior["withheld"] < 500):
        return ["prior", []]
    target = Fraction(tax * 9, 10)
    if not ca or agi < 1000000:
        target = min(target, Fraction(prior["tax"] * (11 if prior["agi"] > 150000 else 10), 10))
    if withheld >= target:
        return ["withholding", []]
    # Form 2210 Part III and FTB 5805 Worksheet II. Compare cumulative
    # fractions independently, ignoring payments made after the last deadline.
    periods = [3, 7, 7, 10] if ca else [1, 2, 3, 4]
    gaps = [max(0, (target - withheld) * share / periods[-1] - sum(payments[:i]))
            for i, share in enumerate(periods, 1)]
    return ["possible" if any(gaps) else "timely", [ceil(gap * 100) for gap in gaps]]


def verify_2025(rules):
    rng = random.Random(22105805)
    cases = [sample(rng, bool(i % 2)) for i in range(4000)]
    module = Path(__file__).resolve().parents[1] / "src/CSweet.TaxEngine.Forms/OfflineInstallments.js"
    program = module.read_text(encoding="utf-8") + DRIVER
    result = subprocess.run(["node", "-e", program], input=json.dumps(dict(rules=rules, cases=cases)),
                            capture_output=True, text=True, encoding="utf-8", timeout=30, check=True)
    counts = Counter()
    for i, (case, actual) in enumerate(zip(cases, json.loads(result.stdout), strict=True)):
        reference = expected(case)
        if actual != reference:
            raise ValueError(f"Installment example {i} {case} expected {reference}, got {actual}")
        counts[actual[0]] += 1
    if set(counts) != {"threshold", "prior", "withholding", "timely", "possible"}:
        raise ValueError("Incomplete underpayment decision coverage")
    print(len(cases), "regular installment scenarios verified", dict(counts))
