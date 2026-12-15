"""Independent 2025 check of employee-level wage caps on grouped W-2s."""
from decimal import Decimal, ROUND_HALF_UP
import json
from pathlib import Path
import random
import subprocess


DRIVER = """
const {policy,cap,cases}=JSON.parse(require("node:fs").readFileSync(0,"utf8"));
const answer=cases.map(({owners,rows,joint})=>{
    const data={jobs:rows,assembly:{socialSecurity:policy},socialWageCap:cap,lines:{},joint};
    const result=SocialSecurity.calculate(data,owners,rows);
    return [result.credit,...result.summaries.map(r=>r.excess)];
});
console.log(JSON.stringify(answer));
"""


def verify_2025(policy, cap):
    # Use published values independently of the C# annual limit and JS method.
    if cap != 176100 or policy["employeeBps"] != 620:
        raise ValueError("Check 2025 employee rate and wage base")
    source = Path(__file__).resolve().parents[1] / "src/CSweet.TaxEngine.Forms/OfflineSocialSecurity.js"
    rng = random.Random(202511)
    cases, expected = [], []
    for index in range(3000):
        n = rng.randrange(2, 17)
        joint = index % 3 != 0
        compensation = rng.randint(17_599_200, 17_620_000) if index % 5 == 0 else rng.randint(8_000_000, 24_900_000)
        owners, rows = [], []
        taxes = [Decimal(0)] * (2 if joint else 1)
        amounts = [compensation // n] * n
        amounts[-1] += compensation % n
        for i, cents in enumerate(amounts):
            person = rng.randrange(2) if joint and index % 3 == 1 else int(joint)
            owners.append("spouse" if person else "primary")
            tips = rng.randrange(cents // 5)
            wage = Decimal(cents - tips) / 100
            tips = Decimal(tips) / 100
            tax = ((wage + tips) * Decimal("0.062")).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
            taxes[person] += tax
            rows.append(dict(employer=i, wages=str(wage), tips=str(tips), withheld=str(tax)))
        over = [max(Decimal(0), t - Decimal("10918.20")) for t in taxes]
        cases.append(dict(joint=joint, owners=owners, rows=rows))
        expected.append([int(sum(over).quantize(Decimal(1), rounding=ROUND_HALF_UP)), *[int(x*100) for x in over]])
    actual = subprocess.run(["node", "-e", source.read_text(encoding="utf-8") + DRIVER],
                            input=json.dumps(dict(policy=policy, cap=cap, cases=cases)), capture_output=True,
                            encoding="utf-8", timeout=30, check=True)
    results = json.loads(actual.stdout)
    for index, (result, reference) in enumerate(zip(results, expected, strict=True)):
        if result != reference:
            raise ValueError(f"Wrong excess withholding in synthetic case {index}: {result}, expected {reference}")
    print(f"Social Security calculations independently verified for {len(results)} synthetic returns")
