"""Test field transfers against the government originals. Synthetic evidence only."""
import argparse
import base64
import hashlib
import io
import json
import logging
from pathlib import Path
import re
import subprocess
import tempfile
import xml.etree.ElementTree as et
import zipfile

from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src/CSweet.UI/Components/Finance/OfficialTransfer2025.html"
BLANKS = {"1040":"f1040", "8812":"f1040s8", "CA540":"ca540", "EIC":"f1040sei"}
NS = "{http://ns.adobe.com/xfdf/}"
TEST = r"""
const assert = require("node:assert/strict");
const data = JSON.parse(require('node:fs').readFileSync(0, "utf8"));
const person = {
    primary:{first:"Test",middle:"A",last:"O'Neil",occupation:"Writing & Editing",ssn:"123456789",dob:"1985-03-16"},
    spouse:data.joint ? {first:"Other",middle:"",last:"Example",occupation:"Clerk",ssn:"234567890",dob:"1986-08-23"} : null,
    children:["345678901","456789012"].slice(0,data.kids).map((ssn,i)=>({first:"Test",last:"Child",ssn,dob:"201"+(i+2)+"-01-07",relation:"Child"})),
    address:{street:"77 Example <A>",unit:"",city:"Sacramento",zip:"95814",county:"Sacramento"}
};
const redacted = prepare(data,null);
assert(!JSON.stringify(redacted).includes('123456789'));
assert(!JSON.stringify(redacted).includes('Example'));
const bad = structuredClone(person);
bad.primary.ssn = '000123456';
assert.throws(()=>prepare(data,bad));
if (data.joint) {
    const duplicate = structuredClone(person);
    duplicate.spouse.ssn = person.primary.ssn;
    assert.throws(()=>prepare(data,duplicate));
}
if (data.kids) {
    const adult = structuredClone(person);
    adult.children[0].dob = '2006-11-11';
    assert.throws(()=>prepare(data,adult));
}
const output = Object.entries(prepare(data,person)).map(([name,fields])=>[name,xfdf(name,fields)]);
console.log(JSON.stringify(Object.fromEntries(output)));
"""


def check(ok, reason):
    if not ok:
        raise ValueError(reason)


def unpack(node, prefix=""):
    for field in node.findall(NS + "field"):
        key = prefix + field.attrib["name"]
        value = field.find(NS + "value")
        if value is None:
            yield from unpack(field, key + ".")
        else:
            yield key, value.text


PDFBOX_SHA512 = "768847238f683568507bf73570a2b6fedcbe58b25c7b4f97fba536ba110b290fe96ba065aed58629d41fb94857d76bc1978c2f31d294b553c69f287f71ee9600"


def roundtrip(jar, original, xml, values):
    """Optional integration check against the pinned Apache PDFBox 3.0.8 CLI."""
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        src, data, target = root / "orig.pdf", root / "example.xfdf", root / "imported.pdf"
        src.write_bytes(original)
        data.write_text(xml, encoding="utf-8")
        process = subprocess.run(["java", "-Dpdfbox.fontcache=" + temp, "-jar", str(jar),
                                  "import:xfdf", "-i", str(src), "--data", str(data), "-o", str(target)],
                                 capture_output=True, timeout=75)
        check(process.returncode == 0 and target.is_file(), "PDFBox import failed")
        fields = PdfReader(io.BytesIO(target.read_bytes()), strict=True).get_fields()
        for key, value in values.items():
            f = fields[key]
            if f.get("/FT") == "/Btn":
                if "/Opt" in f:
                    value = str(f["/Opt"].index(value))
                value = "/" + value
                widgets = [w.get_object() for w in f.get("/Kids", [f.indirect_reference])]
                check(any(w.get("/AS") == value for w in widgets), "appearance " + key)
            check(str(f.get("/V")) == value, "import " + key)


def verify(folder, forms, sample, jar):
    # Only execute the repository's own pure functions. Never run code from an archive.
    template = SOURCE.read_text(encoding="utf-8")
    script = template.split("<script>")[1].split("</script>")[0]
    sha = base64.b64encode(hashlib.sha256(script.encode()).digest()).decode()
    with zipfile.ZipFile(folder / f"official-{sample}.zip") as z:
        page = z.read("Start.html").decode()
        raw = re.search(r'<script type="application/json" id="source">([^<]+)</script>', page).group(1)
        check(page == template.replace("__SCRIPT_HASH__", sha).replace("__TRANSFER__", raw), "template or CSP changed")
        data = json.loads(raw)
        check("123456789" not in page and "O'Neil" not in page, "Unexpected saved identity")
        result = subprocess.run(["node", "-e", script.split("\nfunction start()")[0] + TEST],
                                input=raw, text=True, check=True, capture_output=True)
        transfers = json.loads(result.stdout)
        check(sorted(z.namelist()) == sorted(["Start.html"] + [key + ".pdf" for key in transfers]), "extra files")
        for key, xml in transfers.items():
            binary = z.read(key + ".pdf")
            check(binary == (forms / (BLANKS[key] + ".pdf")).read_bytes(), key + " original changed")
            pdf = PdfReader(io.BytesIO(binary), strict=True)
            fields = pdf.get_fields()
            tree = et.fromstring(xml)
            check(tree.find(NS+"f").attrib["href"] == key + ".pdf", "wrong target")
            pairs = list(unpack(tree.find(NS+"fields")))
            values = dict(pairs)
            check(len(values) == len(pairs), "duplicate field")
            for name, value in pairs:
                check(name in fields and value, name)
                field = fields[name]
                if field['/FT'] == '/Btn':
                    if "/Opt" in field:
                        check(value in field["/Opt"], name)
                    else:
                        check('/'+value in field["/_States_"], name)
                if '/MaxLen' in field:
                    check(len(value) <= field['/MaxLen'], name)
            if key == "1040":
                check(values["topmostSubform[0].Page1[0].f1_16[0]"] == "123456789", key)
                check(values["topmostSubform[0].Page2[0].f2_40[0]"] == "Writing & Editing", key)
                check("77 Example <A>" in values.values(), "xml escape")
                if sample in ["family25","ocr-family25","live-family25"]:
                    check(values["topmostSubform[0].Page2[0].f2_31[0]"] == "8382", "federal refund")
            if key == "CA540":
                check(values["540_form_1007"] == "123-45-6789", key)
                if sample in ["family25","ocr-family25","live-family25"]:
                    check(values["540_form_5007"] == "1800" and values["540_form_2030"] == "750", "CA refund")
            if sample == "single25" and key == "CA540":
                check(values["540_form_5006"] == "2474" and values["540_form_3011"] == "301", "CA due")
            if sample == "single25" and key == "1040":
                check(values["topmostSubform[0].Page2[0].f2_35[0]"] == "6954", "federal due")
            if key == "EIC":
                check("345-67-8901" in values.values() and "12" in values.values(), "missing EIC child")
            if jar:
                roundtrip(jar, binary, xml, values)
            print(sample, key, len(pairs), "original and field data verified", "with PDFBox" if jar else "")


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("folder", type=Path)
    cli.add_argument("forms", type=Path)
    cli.add_argument("--windows-ocr", action="store_true")
    cli.add_argument("--pdfbox", type=Path, help="Optional Apache PDFBox 3.0.8 application JAR")
    opts = cli.parse_args()
    if opts.pdfbox:
        check(hashlib.sha512(opts.pdfbox.read_bytes()).hexdigest() == PDFBOX_SHA512, "Unrecognized PDFBox binary")
    for sample in ["wages25", "family25", "single25"] + (["ocr-family25"] if opts.windows_ocr else []):
        verify(opts.folder, opts.forms, sample, opts.pdfbox)
