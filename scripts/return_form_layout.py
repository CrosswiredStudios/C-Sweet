"""Check final draft widgets against reviewed printed box centres, independent of field numbering."""
import json
from pathlib import Path

from return_form_fields import check, unique


def expand(blocks):
    cells = {}
    for block in blocks:
        page = block["page"]
        check(type(page) is int and page > 0 and block["rows"] and block["columns"], "Empty layout group")
        for pattern, x in block["columns"].items():
            check(pattern.count("*") == 1 and type(x) is int and 0 < x < 612, "Invalid printed column")
            for row, y in block["rows"].items():
                line = pattern.replace("*", row)
                check(type(y) is int and 0 < y < 792 and line not in cells, f"Invalid printed row {line}")
                cells[line] = (page, x, y)
    check(len(set(cells.values())) == len(cells), "Overlapping box centres")
    return cells


def load(year, section="forms"):
    path = Path(__file__).with_name("return-forms") / "landmarks" / f"{year}.json"
    data = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique)
    check(data["year"] == year and {"1040", "1065", "K1", "E"} <= data["forms"].keys(), "Incomplete print landmarks")
    return {kind: expand(blocks) for kind, blocks in data[section].items()}


def verify_boxes(kind, mapping, widgets, expected):
    check(mapping.keys() == expected.keys(), f"Review {kind} printed lines {mapping.keys() ^ expected.keys()}")
    for line, (page, x, y) in expected.items():
        address = mapping[line]
        widget = widgets[address][1]
        left, bottom, right, top = map(float, widget["/Rect"])
        # Letter paper, with the expected position measured from the top left.
        check(address[0] == page and left < right and bottom < top and
              abs((left + right) / 2 - x) <= 2 and abs(792 - (top + bottom) / 2 - y) <= 2,
              f"{kind} line {line} must be on page {page} at ({x}, {y})")
