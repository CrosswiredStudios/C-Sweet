"""Read and validate the reviewed numeric field mappings used by the draft PDF builder."""
import json
import re
from pathlib import Path


def unique(pairs):
    result = dict(pairs)
    if len(pairs) != len(result):
        raise ValueError("Duplicate profile property")
    return result


def profile(year):
    path = Path(__file__).with_name("return-forms") / f"{year}.json"
    data = json.loads(path.read_text("utf-8"), object_pairs_hook=unique)
    if data["Schema"] != 1 or data["Year"] != year or data["Revision"] < 1:
        raise ValueError("Invalid form profile")
    pins = data["Sources"]
    fields = data["Fields"]
    if not pins or set(fields) != set(pins) | {"STATE"}:
        raise ValueError("Missing form source or mapping")
    for kind, (name, digest) in pins.items():
        if not re.fullmatch("[A-Z0-9]+", kind) or not re.fullmatch("(?:f[a-z0-9]+|ca540|ca568(?:-k-1)?)", name) or not re.fullmatch("[A-F0-9]{64}", digest):
            raise ValueError("Invalid public source pin")
    for kind, mapping in fields.items():
        for key, pair in mapping.items():
            if not re.fullmatch("[a-zA-Z0-9]+", key) or len(pair) != 2 or any(type(n) is not int or n < 1 for n in pair):
                raise ValueError("Invalid field coordinate")
            mapping[key] = tuple(pair)
        if not mapping or len(set(mapping.values())) != len(mapping):
            raise ValueError(f"Ambiguous mapping for {kind}")
    return pins, fields


def check(condition, description):
    if not condition:
        raise ValueError(description)


def mapped_widgets(document, kind, mapping):
    ids = {field.indirect_reference.idnum: key for key, field in document.get_fields().items()}
    result = {}
    for page_no, page in enumerate(document.pages, 1):
        for ref in page["/Annots"]:
            obj = ref.get_object()
            if kind.startswith("CA"):
                # The FTB uses flat field names, plus separate shared identity
                # widgets that must stay empty. Only touch mapped numeric boxes.
                m = re.search(r"(\d{4})$", str(obj.get("/T", "")))
                if not m or (page_no, int(m[1])) not in mapping.values():
                    continue
                key = page_no, int(m[1])
                check(key not in result and obj["/FT"] == "/Tx" and obj["/Subtype"] == "/Widget" and
                      ids[ref.idnum] == obj["/T"], key)
                result[key] = ids[ref.idnum], obj
                continue
            name = ids[ref.idnum]
            check(obj["/Subtype"] == "/Widget" and
                  (name == obj["/T"] if kind == "STATE" else
                   name.endswith("." + obj["/T"]) and ref in obj["/Parent"]["/Kids"]), name)
            tag = obj["/T"].split("[")[0]
            if tag.startswith(f"f{page_no}_") and tag.split("_")[1].isdigit():
                key = page_no, int(tag.split("_")[1])
                if key in mapping.values():
                    check(key not in result and obj["/FT"] == "/Tx", name)
                    result[key] = name, obj
    check(len(result) == len(mapping), (kind, mapping.values(), result.keys()))
    return result
