"""Stage, compare and compile the private partnership review for a form edition."""
import argparse
from copy import deepcopy
from datetime import date
import difflib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
FORMS = ROOT / "scripts/return-forms"
# Only implemented operations can appear in reviewed data. Their PDF targets
# are verified a second time against the actual widget types by the kit builder.
OPERATIONS = {
    "scheduleB": {"noOnly": ("no",), "zeroCount": ("count",), "reviewOnly": (),
                  "smallPartnership": ("yes", "no"), "auditRegime": ("yes", "no", "count")},
    "form568": {"noOnly": ("radio",), "answer": ("radio",), "reviewOnly": (),
                "relatedMembers": ("radio",), "tradeName": (), "cashDistribution": ("radio",), "remittance": ("radio",)}
}
# These questions have extra code-owned requirements and companion fields.
SPECIAL = {"scheduleB": {"4": "smallPartnership", "33": "auditRegime"},
           "form568": {"N": "cashDistribution", "AA": "relatedMembers", "EE": "tradeName", "KK1": "remittance"}}


def require(ok, label):
    if not ok:
        raise ValueError("Invalid partnership review: " + label)


def unique(pairs):
    result = {}
    for name, value in pairs:
        require(name not in result, "duplicate key " + name)
        result[name] = value
    return result


def read(path):
    return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique)


def integer(value, minimum=1):
    return type(value) is int and minimum <= value <= 999_999_999


def label(value, year):
    require(isinstance(value, str) and value.strip(), "empty prompt or group")
    text = value.replace("{year}", str(year))
    require(not re.search(r"[{}<>\x00-\x1f]", text), "invalid text or placeholder")
    return text


def rows(flow, section):
    for group in flow[section]:
        yield from group["questions"]


def attachment_rows(source, year):
    # These are the supported source amounts, including the confirmed
    # zero categories of the ordinary-income-only Statement A workflow.
    allowed = {"qbi": {"Ordinary", "Rental", "Royalty", "Gain1231", "OtherIncome",
                       "Section179", "OtherDeductions", "Wages", "Ubia", "Reit"},
               "fedOther": {"advertising", "bank", "insurance", "legal", "office", "professional",
                            "software", "travel", "utilities"},
               "caOther": {"11", "13", "14"}}
    require(isinstance(source, dict) and set(source) == set(allowed), "statement types")
    result = {}
    for key, fields in allowed.items():
        rows = source[key]
        require(isinstance(rows, list) and len(rows) == len(fields), key + " rows")
        compiled = []
        for row in rows:
            require(isinstance(row, list) and len(row) == 2 and isinstance(row[0], str), key + " source")
            text = label(row[1], year)
            require(len(text) <= 48 and text.isascii() and text.isprintable(), key + " label")
            compiled.append([row[0], text])
        require({r[0] for r in compiled} == fields and len({r[1] for r in compiled}) == len(fields), key + " coverage")
        result[key] = compiled
    # California presents these together on one page with a final total.
    labels = [" ".join(text.casefold().split()) for _, text in result["caOther"] + result["fedOther"]]
    require(len(labels) <= 12 and len(set(labels)) == len(labels) and "total other deductions" not in labels,
            "combined expense statement labels")
    return result


def partner_notice(policy, year):
    require(isinstance(policy, dict) and set(policy) ==
            {"method", "exception", "widget", "extendedLast", "scope", "notice"} and
            policy["method"] == "domestic-small-v1", "K-3 notice method")
    pair = policy["exception"]
    require(isinstance(pair, list) and len(pair) == 2 and integer(pair[0]) and integer(pair[1], 0)
            and isinstance(policy["widget"], str) and re.fullmatch(rf"c{pair[0]}_\d+\[0\]", policy["widget"]),
            "Schedule K exception checkbox")
    cutoff = policy["extendedLast"]
    require(isinstance(cutoff, str) and re.fullmatch(r"\d{4}-\d{2}-\d{2}", cutoff) and
            date.fromisoformat(cutoff).year == year+1, "extended K-3 request cutoff")
    lines = policy["notice"]
    require(isinstance(lines, list) and 1 <= len(lines) <= 3 and all(isinstance(v, str) and
            "{year}" in v and "K-3" in v and v.isascii() and len(v) <= 94 for v in lines), "K-3 notice")
    return {"method": policy["method"], "extendedLast": cutoff, "scope": label(policy["scope"], year),
            "notice": [label(v, year) for v in lines]}


def compile_review(flow, profile):
    """Return only the text, operations and limits used at run time."""
    require(isinstance(flow, dict) and set(flow) ==
            {"schema", "year", "revision", "status", "sources", "limits", "partnerNotice", "attachmentRows", *OPERATIONS}, "top-level keys")
    year = profile["Year"]
    expected = profile.get("PartnershipReview")
    require(type(flow["schema"]) is int and flow["schema"] == 1 and integer(flow["year"]) and
            flow["year"] == year and flow["status"] == "reviewed", "unreviewed edition or wrong year")
    require(expected and integer(flow["revision"]) and flow["revision"] == expected["revision"], "revision")
    registry = {**profile["Sources"], **profile["Attachments"]}
    require(flow["sources"] == {k: registry[k][1] for k in ("1065", "B1", "B2", "CA568")}, "form digests")
    limits = flow["limits"]
    require(isinstance(limits, dict) and set(limits) == {"receiptsBelow", "assetsBelow", "reportOwnershipAtPercent"} and
            all(integer(n) for n in limits.values()) and limits["reportOwnershipAtPercent"] <= 100, "thresholds")
    result = {"year": year, "revision": flow["revision"], "limits": limits}
    result["partnerNotice"] = partner_notice(flow["partnerNotice"], year)
    result["attachmentRows"] = attachment_rows(flow["attachmentRows"], year)
    for section, operations in OPERATIONS.items():
        seen, targets, compiled = set(), set(), []
        require(isinstance(flow[section], list) and flow[section], section)
        for group in flow[section]:
            require(isinstance(group, dict) and set(group) == {"title", "questions"} and
                    isinstance(group["questions"], list) and group["questions"], section + " group")
            title = label(group["title"], year)
            for item in group["questions"]:
                require(isinstance(item, dict), section + " question")
                key, op = item.get("id"), item.get("action")
                require(isinstance(key, str) and re.fullmatch(r"[A-Z0-9][a-zA-Z0-9]{0,7}", key) and
                        key not in seen, section + " duplicate or invalid question")
                seen.add(key)
                require(isinstance(op, str) and op in operations and
                        set(item) == {"id", "prompt", "action", *operations[op]}, section + " operation " + key)
                require(SPECIAL[section].get(key) == (op if op in SPECIAL[section].values() else None),
                        section + " special question " + key)
                for target in operations[op]:
                    value = item[target]
                    if target == "radio":
                        require(integer(value), "radio " + key)
                    else:
                        require(isinstance(value, list) and len(value) == 2 and
                                integer(value[0]) and integer(value[1], 0), "widget " + key)
                        value = tuple(value)
                    require(value not in targets, section + " repeated widget " + key)
                    targets.add(value)
                compiled.append({"id": key, "prompt": label(item["prompt"], year), "action": op, "group": title})
        require(seen == set(expected[section].split()) and seen.issuperset(SPECIAL[section]), section + " coverage")
        result[section] = compiled
    return result


def load_review(profile):
    source = read(FORMS / "flows" / f"{profile['Year']}.json")
    return source, compile_review(source, profile)


def stage(source, year, destination):
    require(source["year"] < year <= 9999, "target year")
    candidate = deepcopy(source)
    candidate.update(year=year, revision=1, status="candidate",
                     sources=dict.fromkeys(source["sources"], "REVIEW"))
    candidate["partnerNotice"]["extendedLast"] = "REVIEW"
    destination.parent.mkdir(parents=True, exist_ok=True)
    with destination.open("x", encoding="utf-8", newline="\n") as stream:
        stream.write(json.dumps(candidate, ensure_ascii=False, indent=2) + "\n")


def comparison(source, candidate):
    def lines(flow):
        return json.dumps(flow, sort_keys=True, ensure_ascii=False, indent=2).splitlines()
    return "\n".join(difflib.unified_diff(lines(source), lines(candidate),
                                          fromfile=str(source["year"]), tofile=str(candidate["year"]), lineterm=""))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=["check", "stage", "compare"])
    parser.add_argument("year", type=int)
    parser.add_argument("target", nargs="?")
    args = parser.parse_args()
    flow, review = load_review(read(FORMS / f"{args.year}.json"))
    if args.operation == "check":
        print(args.year, "revision", review["revision"], {k: len(review[k]) for k in OPERATIONS})
    elif not args.target:
        parser.error("Supply a target year to stage or a candidate file to compare.")
    elif args.operation == "stage":
        target = int(args.target)
        path = ROOT / f"artifacts/rule-review/{target}/partnership.json"
        stage(flow, target, path)
        print(path)
    else:
        print(comparison(flow, read(Path(args.target))))
