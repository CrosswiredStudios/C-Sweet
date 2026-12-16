"""Compare reviewed tax-year inventories without activating or copying rules."""
import argparse
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
START = "<!-- tax-rollover:begin -->"
END = "<!-- tax-rollover:end -->"


def read(path, year):
    value = json.loads(path.read_text(encoding="utf-8-sig"))
    if value["Year"] != year or value["Schema"] != 1 or value["Revision"] < 1:
        raise ValueError(f"Unexpected tax edition in {path}")
    return value


def workflows(profile, year):
    """Include nested interview rules even after both editions have an assembly."""
    found = {}
    for section, label in (("PersonalAssembly", "Household"), ("BusinessAssembly", "Business"),
                           ("Payments", "Payment")):
        if section not in profile:
            continue
        plan = profile[section]
        if plan.get("year") != year or type(plan.get("revision")) is not int or plan["revision"] < 1:
            raise ValueError(f"Check {section} edition for {year}")
        for key, rule in plan.items():
            if key in ("year", "revision", "lineLabels", "stateOnlyItemization", "federalCopyExceptions"):
                continue
            found[f"{label} · `{key}`"] = rule
    if "WageDraft" in profile:
        wage = profile["WageDraft"]
        if wage.get("Year") != year:
            raise ValueError(f"Check WageDraft edition for {year}")
        found["Standalone · `WageDraft`"] = {k: v for k, v in wage.items() if k != "Year"}
    return found


def workflow_rows(base, target):
    before, after = base["workflows"], target["workflows"]

    def label(source, name):
        if name not in source:
            return "absent"
        rule = source[name]
        if isinstance(rule, list):
            return "1 entry" if len(rule) == 1 else f"{len(rule)} entries"
        if isinstance(rule, dict):
            method = rule.get("method", rule.get("Method"))
            if method:
                return f"`{method}`"
        return "present"

    for name in sorted(before.keys() | after.keys(), key=lambda key: key.strip("`")):
        if name not in after:
            review = f'Review for {target["year"]}'
        elif name not in before:
            review = "Check new flow"
        elif before[name] == after[name]:
            review = "Verify unchanged inputs"
        else:
            review = "Compare changes"
        yield f"| {name} | {label(before, name)} | {label(after, name)} | {review} |"


def member_workflows(path, year, revision):
    """Show agent-side K-1 and Form 8995 options beside the offline flows."""
    if not path.is_file():
        return {}
    rows = json.loads(path.read_text(encoding="utf-8"))
    matches = [row for row in rows if row["Year"] == year]
    if not matches:
        return {}
    row = matches[0]
    if len(matches) != 1 or row["RulesRevision"] != revision:
        raise ValueError(f"Check the member workflow for {year} against rule revision {revision}")
    summary = {f"TaxPrep · `{label}`": {"method": row[key]}
            for key, label in [("Projection", "K-1 import"), ("Qbi", "Form 8995 from Statements A")]
            if row[key] is not None}
    if cash := row.get("CashDistributions"):
        summary["TaxPrep · `K-1 box 19 cash`"] = {"method": cash["Method"]}
    if rental := row.get("RentalQbi"):
        summary["TaxPrep · `Schedule E to Form 8995`"] = {"method": rental["Method"]}
    return summary


def edition(root, agent, year):
    forms = root / "scripts/return-forms"
    profile = read(forms / f"{year}.json", year)
    source = agent / "src/CSweet.Agent.Finance.TaxPrep"
    rules = read(source / f"Rules/{year}.json", year)
    if rules["Stage"] != "review":
        raise ValueError("Compare candidates with TaxPrep's tax-edition.py first")
    # Compare logical roles. The same state table can use a new filename.
    docs = [("table." if section == "Tables" else "") + key
            for section in ("Tables", "Sources", "Attachments") for key in profile.get(section, {})]
    files = [name for section in ("Tables", "Sources", "Attachments")
             for name, _digest in profile.get(section, {}).values()]
    if len(files) != len(set(files)) or len(docs) != len(set(docs)):
        raise ValueError("Duplicate public document")
    flow = forms / f"flows/{year}.json"
    state = "absent"
    if flow.is_file():
        review = json.loads(flow.read_text(encoding="utf-8"))
        if review["year"] != year:
            raise ValueError("Partnership flow year mismatch")
        state = f'{review["status"]} r{review["revision"]}'
    resources = root / "src/CSweet.TaxEngine.Forms/Forms"
    return {
        "year": year, "forms": profile["Revision"], "rules": rules["Revision"],
        "flow": state, "kit": (resources / f"OfficialTransfer{year}.bin").is_file(),
        "workflows": workflows(profile, year) | member_workflows(
            source / "MemberWorkflows.json", year, rules["Revision"]),
        "Source IDs": set(docs),
        "Form mappings": set(profile["Fields"]),
        "Forms configuration": set(profile) - {"Year", "Schema", "Revision", "Tables", "Sources", "Attachments", "Fields"},
        "TaxPrep rule sections": set(rules) - {"Year", "Schema", "Revision", "Stage", "Sources"}
    }


def inventory(base, target):
    if base["year"] >= target["year"]:
        raise ValueError("Use an earlier year as the baseline")
    title = f'| Inventory | {base["year"]} | {target["year"]} |'
    lines = [START, title, "| --- | --- | --- |"]
    for label, key in [("TaxPrep rule revision", "rules"), ("Forms revision", "forms"),
                       ("Pinned public sources", "Source IDs"), ("Partnership interview", "flow"),
                       ("Official transfer bundle", "kit")]:
        def display(item):
            value = item[key]
            if isinstance(value, set):
                return str(len(value))
            if isinstance(value, bool):
                return "present" if value else "absent"
            return str(value)
        lines.append(f"| {label} | {display(base)} | {display(target)} |")
    lines.append("")
    for group in ("Source IDs", "Form mappings", "Forms configuration", "TaxPrep rule sections"):
        for left, right in ((base, target), (target, base)):
            diff = sorted(left[group] - right[group])
            if diff:
                labels = ", ".join(f"`{key}`" for key in diff)
                lines.append(f'- **{group}** · {left["year"]} only ({len(diff)}) · {labels}')
    if base["workflows"] or target["workflows"]:
        lines.extend(["", f'| Configuration | {base["year"]} | {target["year"]} | Next review |',
                      "| --- | --- | --- | --- |", *workflow_rows(base, target)])
    return "\n".join(lines + [END])


def update(text, report):
    if text.count(START) != 1 or text.count(END) != 1 or text.index(START) >= text.index(END):
        raise ValueError("Expected one marked inventory section")
    return text.split(START)[0] + report + text.split(END)[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=int)
    parser.add_argument("target", type=int)
    parser.add_argument("--tax-prep-root", type=Path, required=True)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Fail if the checklist inventory is out of date")
    mode.add_argument("--refresh", action="store_true", help="Replace only the marked inventory in the target checklist")
    args = parser.parse_args()
    report = inventory(*(edition(ROOT, args.tax_prep_root, year) for year in (args.baseline, args.target)))
    if not (args.check or args.refresh):
        print(report)
        return
    path = ROOT / f"docs/implementation/features/finance-{args.target}-rollover.md"
    original = path.read_text(encoding="utf-8")
    revised = update(original, report)
    if original != revised:
        if args.check:
            parser.error(f"Inventory changed in {path.name}. Review the diff with --refresh.")
        path.write_text(revised, encoding="utf-8", newline="\n")
    print(f"Inventory matches {args.baseline} and {args.target}. Review the manual checklist separately.")


if __name__ == "__main__":
    main()
