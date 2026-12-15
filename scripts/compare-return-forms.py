"""Create a local review worksheet from two annual draft maps and their pinned blank forms."""
import argparse
import hashlib
import io
import logging
from pathlib import Path
from typing import NamedTuple

from pypdf import PdfReader

from return_form_fields import check, mapped_widgets, profile


class Cell(NamedTuple):
    address: tuple
    name: str
    rectangle: tuple
    flags: int
    limit: int | None
    alignment: int

    def label(self):
        page, slot = self.address
        return f"p{page} field {slot}"


def read_cells(path, digest, form, mapping):
    check(path.is_file() and not path.is_symlink() and path.stat().st_size <= 16 * 1024 * 1024,
          f"Expected a cached blank form at {path}")
    raw = path.read_bytes()
    check(hashlib.sha256(raw).hexdigest().upper() == digest, f"Unreviewed edition of {form} in {path}")
    widgets = mapped_widgets(PdfReader(io.BytesIO(raw)), form, mapping)
    cells = {}
    for line, address in mapping.items():
        name, widget = widgets[address]
        rect = tuple(round(float(x), 2) for x in widget["/Rect"])
        check(len(rect) == 4 and not widget.get("/V"), f"Expected a blank box for {form} line {line}")
        cells[line] = Cell(address, name, rect, int(widget.get("/Ff", 0)),
                           widget.get("/MaxLen"), int(widget.get("/Q", 0)))
    return cells


def forms(cache, year):
    pins, maps = profile(year)
    return {form: read_cells(cache / str(year) / (name + ".pdf"), digest, form, maps[form])
            for form, (name, digest) in pins.items()}


def differences(before, after):
    old_owners = {cell.address: line for line, cell in before.items()}
    for line in dict.fromkeys([*after, *before]):
        old, new = before.get(line), after.get(line)
        changes = []
        if old is None:
            changes.append("added")
        elif new is None:
            changes.append("removed")
        else:
            for field, description in (("address", "renumbered"), ("name", "PDF name"),
                                       ("rectangle", "position or size"), ("flags", "flags"),
                                       ("limit", "length limit"), ("alignment", "alignment")):
                if getattr(old, field) != getattr(new, field):
                    changes.append(description)
        previous = old_owners.get(new.address) if new else None
        reused = previous is not None and previous != line
        if reused:
            changes.append(f"reuses line `{previous}` field")
        if changes:
            yield line, old, new, changes, reused


def review(baseline, target, previous, current):
    check(baseline < target, "Use an earlier baseline")
    text = [f"# Review {baseline} to {target} draft field changes", "",
            "Use the pinned blank PDFs to verify the printed line, formula and meaning for every form. "
            "Compare the instructions even when the field name and position stayed the same. "
            "A missing mapping may reflect incomplete coverage. This report cannot approve a return.", "",
            "This covers mapped numeric boxes in agency draft templates. Review unmapped fields, checkboxes, "
            "independent attachments, private completion steps and the state worksheet separately. "
            "Field numbers are PDF identifiers within a page. Coordinates are compared to 0.01 point.", "",
            f"| Form | {baseline} fields | {target} fields | Changed rows | Reused for a different line |",
            "| --- | ---: | ---: | ---: | ---: |"]
    unmatched, tasks = [], []
    for form in sorted(previous.keys() | current.keys()):
        before, after = previous.get(form, {}), current.get(form, {})
        if not before or not after:
            unmatched.append(f"- [ ] `{form}` has mappings only in {baseline if before else target}. "
                         "Confirm coverage or document its replacement.")
            text.append(f"| {form} | {len(before)} | {len(after)} | Whole form | — |")
            continue
        rows = list(differences(before, after))
        reused = sum(row[-1] for row in rows)
        text.append(f"| {form} | {len(before)} | {len(after)} | {len(rows)} | {reused} |")
        tasks.extend(["", f"## {form}", "", "- [ ] Review the instructions and remaining lines.", ""])
        for key, old, new, changes, _ in rows:
            start, end = old.label() if old else "—", new.label() if new else "—"
            tasks.append(f"- [ ] `{key}` · {start} → {end} · {', '.join(changes)}")
    if unmatched:
        text.extend(["", "## Whole forms to review", "", *unmatched])
    return "\n".join(text + tasks).rstrip() + "\n"


def save_review(path, report):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("x", encoding="utf-8", newline="\n") as stream:
        stream.write(report)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=int)
    parser.add_argument("target", type=int)
    parser.add_argument("--cache", type=Path, default=Path(__file__).resolve().parents[1] / "artifacts/public-forms")
    parser.add_argument("--output", type=Path, help="Create a new Markdown checklist without replacing prior notes")
    args = parser.parse_args()
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    if args.target <= args.baseline:
        parser.error("Use an earlier baseline")
    report = review(args.baseline, args.target, forms(args.cache, args.baseline), forms(args.cache, args.target))
    if args.output:
        save_review(args.output, report)
        print(args.output)
    else:
        print(report, end="")


if __name__ == "__main__":
    main()
