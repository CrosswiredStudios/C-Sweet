"""Offline tests for the public forms cache. No government or taxpayer files required."""
import hashlib
import json
from pathlib import Path
import runpy
import tempfile
import unittest
from unittest.mock import patch

api = runpy.run_path(str(Path(__file__).with_name("fetch-return-sources.py")))
ensure, plan = api["ensure"], api["plan"]
PDF = b"%PDF-1.4\nsynthetic"
HASH = hashlib.sha256(PDF).hexdigest().upper()


class PublicSourceTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.file = self.folder / "f1040.pdf"

    def acquire(self, fetch=None, offline=False):
        return ensure(self.folder, "f1040", HASH, ("archive", "current"),
                      offline, fetch or (lambda _: self.fail("Unexpected network request")))

    def test_missing_offline_then_fetch_once_and_reuse(self):
        with self.assertRaises(FileNotFoundError):
            self.acquire(offline=True)
        self.assertEqual("fetched", self.acquire(lambda _: PDF))
        self.assertEqual("verified", self.acquire())
        self.assertEqual("verified", self.acquire(offline=True))
        self.assertEqual(PDF, self.file.read_bytes())
        self.assertEqual([self.file], list(self.folder.iterdir()))

    def test_bad_cache_is_preserved_even_when_downloads_allowed(self):
        self.file.write_bytes(PDF + b"wrong edition")
        with self.assertRaises(ValueError):
            self.acquire()
        self.assertEqual(PDF + b"wrong edition", self.file.read_bytes())

    def test_untrusted_response_is_never_published(self):
        for raw in [b"not a PDF", PDF + b"wrong edition"]:
            with self.assertRaises(ValueError):
                self.acquire(lambda _: raw)
        self.assertEqual([], list(self.folder.iterdir()))
        self.assertEqual("fetched", self.acquire(lambda url: PDF if url == "current" else PDF + b"x"))

    def test_competing_writer_cannot_be_overwritten(self):
        def competing(_):
            self.file.write_bytes(b"other")
            return PDF
        with self.assertRaises(ValueError):
            self.acquire(competing)
        self.assertEqual(b"other", self.file.read_bytes())

    def test_link_is_never_opened(self):
        with patch.object(Path, "is_symlink", return_value=True), self.assertRaises(ValueError):
            self.acquire()

    def test_only_approved_sources_and_years(self):
        self.assertEqual("https://www.irs.gov/pub/irs-prior/f1040s3--2025.pdf", plan(2025)["f1040s3"][1][0])
        self.assertEqual("https://www.irs.gov/pub/irs-prior/p946--2025.pdf", plan(2025)["p946"][1][0])
        self.assertEqual("https://www.irs.gov/pub/irs-pdf/f1065sb2.pdf", plan(2025)["f1065sb2"][1][-1])
        self.assertEqual("https://www.irs.gov/pub/irs-prior/f1040sa--2025.pdf", plan(2025)["f1040sa"][1][0])
        self.assertEqual("https://www.ftb.ca.gov/forms/2025/2025-540-ca.pdf", plan(2025)["ca540-ca"][1][0])
        self.assertEqual("https://www.irs.gov/pub/irs-prior/f1040sb--2025.pdf", plan(2025)["f1040sb"][1][0])
        self.assertEqual("https://www.ftb.ca.gov/forms/2025/2025-3582-e-file.pdf", plan(2025)["ca3582-e-file"][1][0])
        self.assertEqual("https://www.irs.gov/pub/irs-prior/f1040v--2025.pdf", plan(2025)["f1040v"][1][0])
        self.assertEqual("https://www.irs.gov/pub/irs-pdf/p1040.pdf", plan(2026)["p1040"][1][0])
        for year, count in [(2025, 37), (2026, 13)]:
            entries = plan(year)
            self.assertEqual(count, len(entries))
            for _, urls in entries.values():
                for url in urls:
                    self.assertTrue(url.startswith(("https://www.irs.gov/pub/irs-",
                                                    f"https://www.ftb.ca.gov/forms/{year}/")))
        for name in ["../f1040", "https://example.org/x", "p1040"]:
            bad = dict(Schema=1, Year=2025, Sources={"a": [name, HASH]}, Tables={"b": ["p1040", HASH]})
            with patch.object(Path, "read_text", return_value=json.dumps(bad)), self.assertRaises(ValueError):
                plan(2025)
        with patch.object(Path, "read_text", return_value='{"Year":2025,"Year":2025}'), self.assertRaises(ValueError):
            plan(2025)


if __name__ == "__main__":
    unittest.main()
