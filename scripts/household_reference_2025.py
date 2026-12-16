"""Optional offline cross-check of the 2025 joint household. Synthetic data only.

OpenTaxSolver 23.07 computes Schedule SE, 8995, 8812, 1040 and CA 540.
It does not prepare the rental or partnership returns. See finance-annual-rules.md
for the input assumptions, reconciled rounding difference and release limits.
"""
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path
from tempfile import TemporaryDirectory
import hashlib
import io
import os
import re
import shutil
import subprocess
import tarfile

from partnership_reference_2025 import ledgers, portion


SHA256 = "69b9f6a4ff55f60a70b76233f00459c602ae7abc22854277a344159a2a8eaeea"
ROOT = "OpenTaxSolver2025_23.07_linux64/"
PROGRAMS = {
    "US_1040_Sched_SE": "US_1040_Sched_SE/US_1040_Sched_SE_template.txt",
    "f8995": "Form_8995/Form_8995_template.txt",
    "f8812": "Form_8812/Form_8812_template.txt",
    "US_1040": "US_1040/US_1040_template.txt",
    "CA_540": "CA_540/CA_540_2025_template.txt",
}


def sources(path, work):
    raw = Path(path).read_bytes()
    if hashlib.sha256(raw).hexdigest() != SHA256:
        raise ValueError("Expected the pinned OpenTaxSolver 2025 v23.07 Linux archive")
    # Use only the reviewed sources and template text. Never extract programs,
    # shell scripts, links or arbitrary filenames from the distribution.
    files = ["src/taxsolve_routines.c"]
    files.extend(f"src/taxsolve_{program}_2025.c" for program in PROGRAMS)
    files.extend("tax_form_files/" + template for template in PROGRAMS.values())
    with tarfile.open(fileobj=io.BytesIO(raw), mode="r:gz") as archive:
        for filename in files:
            item = archive.getmember(ROOT + filename)
            if not item.isfile():
                raise ValueError("Expected source file " + filename)
            (work / Path(filename).name).write_bytes(archive.extractfile(item).read())


def compile_tools(work):
    windows = os.name == "nt"
    compiler = shutil.which("cl" if windows else "cc")
    if not compiler:
        raise RuntimeError("Use a Visual Studio x64 developer shell on Windows or install a C compiler.")
    # Disable upstream GUI notification commands. Keep the calculations intact.
    shim = "#include <stdlib.h>\n#include <math.h>\n#define system(...) (0)\n"
    if windows:
        shim += "#include <string.h>\n#define strcasecmp _stricmp\n#define strncasecmp _strnicmp\n#define strdup _strdup\n"
    (work / ("strings.h" if windows else "headless.h")).write_text(shim, encoding="ascii")
    for program in PROGRAMS:
        source = f"taxsolve_{program}_2025.c"
        if windows:
            flags = ["/nologo", "/TC", "/std:c17", "/D_CRT_SECURE_NO_WARNINGS", "/I.", source, f"/Fe:{program}.exe"]
        else:
            flags = ["-include", "headless.h", source, "-o", program, "-lm"]
        subprocess.run([compiler, *flags], cwd=work, check=True, timeout=60)


def solve(work, program, case, **values):
    raw = (work / Path(PROGRAMS[program]).name).read_text(encoding="latin1")
    for key, value in values.items():
        pattern = r"^([ \t]*" + re.escape(key) + r")[ \t]+[^;{\n]*"
        raw, count = re.subn(pattern, lambda m: m[1] + "\t" + str(value) + " ", raw, flags=re.M)
        if count != 1:
            raise ValueError(f"Unexpected {program} template field {key}")
    (work / (case + ".txt")).write_text(raw, encoding="latin1")
    executable = work / (program + (".exe" if os.name == "nt" else ""))
    subprocess.run([str(executable), case + ".txt"], cwd=work, stdin=subprocess.DEVNULL,
                   stdout=subprocess.DEVNULL, check=True, timeout=15)
    result = (work / (case + "_out.txt")).read_text(encoding="latin1")
    entries = {}
    for field, value in re.findall(r"^[ \t]*(\w+)[ \t]*=[ \t]*(-?\d+(?:\.\d+)?)\b", result, re.M):
        number = Decimal(value)
        if entries.setdefault(field, number) != number:
            raise ValueError(f"Conflicting {case} output for {field}")
    return entries


def whole(value):
    return int(Decimal(value).quantize(Decimal(1), rounding=ROUND_HALF_UP))


def schedule_se(returns, combined):
    """Keep the comparison strict even at the one known cents boundary."""
    primary = returns[0]
    if not combined:
        # OTS retains cents until the end. The printed SE totals the amounts
        # entered on lines 10 and 11. Check the inputs and both totals exactly.
        if tuple(primary[k] for k in ("L10", "L11", "L12", "L13")) != (
                Decimal("1717.71"), Decimal("401.72"), Decimal("2119.43"), Decimal("1059.72")):
            raise ValueError("Review the two-earner Schedule SE rounding difference")
    taxes = [whole(r["L10"]) + whole(r["L11"]) for r in returns]
    deductions = [whole(r["L13"]) for r in returns]
    if (sum(taxes) != whole(sum(r["L12"] for r in returns)) or
            sum(deductions) != whole(sum(r["L13"] for r in returns))):
        raise ValueError("Schedule SE rounding changed the joint return")
    for i, record in enumerate(returns):
        if (combined or i) and taxes[i] != whole(record["L12"]):
            raise ValueError("New Schedule SE difference")
    return taxes, deductions


def reference(work, combined, rental_count=0, *, ordinary_only=False):
    # These are reconstructed input facts, never amounts read from the agent.
    # Both rentals have five full months and a half month of service in 2025.
    depreciation = whole(Decimal(330000) * Decimal("5.5") / 330)
    rents = 2 * (24000 - 600 - 3000 - 1000 - 1200 - 200 - depreciation)
    books = list(ledgers(ordinary_only).values())
    ordinary = [portion(company.earnings, 60) for company in books]
    earnings = [share + company.manager_payment for share, company in zip(ordinary, books)]
    state_additions = sum(portion(company.annual_tax, 60) for company in books)
    incomes = [sum(earnings)] if combined else earnings
    se = [solve(work, "US_1040_Sched_SE", f"earner{i}", L2=amt, L8a=120000 if i == 0 else 0)
          for i, amt in enumerate(incomes)]
    if ordinary_only:
        # OTS retains cents. In this fixture the components printed as 1,374
        # and 321 total 1,695 per filer. Check both raw amounts before summing.
        for record in se:
            if tuple(record[k] for k in ("L10", "L11", "L12", "L13")) != (
                    Decimal("1374.17"), Decimal("321.38"), Decimal("1695.55"), Decimal("847.77")):
                raise ValueError("Review the ordinary-income Schedule SE rounding difference")
        taxes = [whole(r["L10"]) + whole(r["L11"]) for r in se]
        deductions = [whole(r["L13"]) for r in se]
    else:
        taxes, deductions = schedule_se(se, combined)
    if combined:
        # Test-only reviewed gross allocations. OTS does not verify these shares.
        north = whole(Decimal(deductions[0]) * 18000 / (18000 + 21000))
        shares = [north, deductions[0] - north]
    else:
        shares = deductions
    base = dict(Status="Married/Joint", Dependents=2, L1a=120000, L25a=16500,
                S1_5=rents + sum(earnings), S1_15=sum(deductions), S2_4=sum(taxes))
    solve(work, "US_1040", "before_qbi", **base)
    eligible_rentals = {line: rents // 2 for line in ("L1_iii_c", "L1_iv_c")[:rental_count]}
    qbi = solve(work, "f8995", "business", FileName1040="before_qbi_out.txt",
                L1_i_c=ordinary[0] - shares[0], L1_ii_c=ordinary[1] - shares[1], **eligible_rentals)
    base["L13a"] = whole(qbi["L15"])
    preliminary = solve(work, "US_1040", "before_credit", **base)
    credit = solve(work, "f8812", "credit", Status=base["Status"], L1=whole(preliminary["L11a"]),
                   L4=2, L13=whole(preliminary["L18"]), L18a=120000 + sum(earnings) - sum(deductions))
    fed = solve(work, "US_1040", "joint", **base, L19=whole(credit["L14"]))
    ca = solve(work, "CA_540", "state", FileName="joint_out.txt", L10=2, L12=120000,
               CA540_Addit_B5=state_additions, L71=1800, CkFYHealthCoverage="Y", CkPayedUseTaxCDTFA="N")

    def fields(result, mapping):
        return {key: whole(result[line]) for key, line in mapping.items()}

    # Direct published field identifiers, independent of the transfer kit.
    checks = {
        "1040": fields(fed, dict(f1_47="L1a", f1_57="L1z", f1_72="L8", f1_73="L9", f1_74="L10",
                                 f1_75="L11a", f2_01="L11b", f2_02="L12", f2_03="L13a", f2_05="L14",
                                 f2_06="L15", f2_08="L16", f2_10="L18", f2_11="L19", f2_13="L21",
                                 f2_14="L22", f2_15="L23", f2_16="L24", f2_17="L25a", f2_20="L25d",
                                 f2_29="L33", f2_35="L37")),
        "S1": fields(fed, dict(f1_09="S1_5", f1_38="S1_10", f2_05="S1_15", f2_30="S1_26")),
        "S2": fields(fed, dict(f1_15="S2_4", f2_24="S2_21")),
        "8812": fields(credit, dict(f1_3="L1", f1_8="L3", f1_9="L4", f1_10="L5", f1_13="L8",
                                    f1_14="L9", f1_17="L12", f1_18="L13", f1_19="L14")),
        "8995": fields(qbi, dict(f1_05="L1_i_c", f1_08="L1_ii_c", f1_18="L2", f1_20="L4", f1_21="L5",
                                 f1_26="L10", f1_27="L11", f1_29="L13", f1_30="L14", f1_31="L15")),
        "CAAdj": fields(ca, {1002: "SchedCA540_A1a", 1027: "SchedCA540_A1z", 1062: "SchedCA540_B5",
                             1064: "SchedCA540_B5c", 3007: "SchedCA540_B10", 3009: "SchedCA540_B10c",
                             3019: "SchedCA540_C15", 4029: "SchedCA540_C26", 4032: "SchedCA540_C27",
                             4034: "SchedCA540_C27c"}),
        "CA540": fields(ca, {1041: "L7a", 1042: "L7", 2015: "L10a", 2016: "L10", 2017: "L11", 2018: "L12",
                             2019: "L13", 2021: "L15", 2022: "L16", 2023: "L17", 2024: "L18", 2025: "L19",
                             2030: "L31", 2031: "L32", 2032: "L33", 2036: "L35", 3006: "L48", 3010: "L64",
                             3011: "L71", 3018: "L78", 3023: "L93", 3025: "L95", 4005: "L100", 5002: "L111",
                             5006: "L114"}),
    }
    for i, values in enumerate(se):
        schedule = fields(values, dict(f1_5="L2", f1_6="L3", f1_7="L4a", f1_9="L4c", f1_12="L6", f1_14="L8a",
                                       f1_17="L8d", f1_18="L9", f1_19="L10", f1_20="L11", f1_22="L13"))
        schedule["f1_21"] = taxes[i]
        checks["SE-spouse" if i else "SE-primary"] = schedule
    for i, row in enumerate(eligible_rentals):
        checks["8995"][f"f1_{11+3*i}"] = whole(qbi[row])
    return checks


def prepare(path):
    with TemporaryDirectory() as tmp:
        root = Path(tmp).resolve()
        sources(path, root)
        compile_tools(root)
        return {"annual-household25": reference(root, False), "allocate25": reference(root, True),
                "rental-qbi25": reference(root, False, 2), "rental-allocate25": reference(root, True, 1),
                "ordinary25": reference(root, False, 2, ordinary_only=True)}
