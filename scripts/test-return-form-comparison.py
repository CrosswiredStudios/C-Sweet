"""Exercise the year comparison without downloads or taxpayer forms."""
from pathlib import Path
import runpy
import tempfile
import unittest

from return_form_layout import expand, load, verify_boxes

tool = runpy.run_path(str(Path(__file__).with_name("compare-return-forms.py")))
Cell = tool["Cell"]
review = tool["review"]


class FieldReview(unittest.TestCase):
    first = Cell((1, 1), "Page.f1_01[0]", (10, 20, 70, 35), 1, 12, 2)
    second = Cell((1, 2), "Page.f1_02[0]", (10, 40, 70, 55), 1, 12, 2)

    def test_reassigned_coordinates_and_missing_lines(self):
        old = {"E": {"a": self.first, "b": self.second}}
        new = {"E": {"a": self.second, "c": self.first}}
        result = review(2025, 2026, old, new)
        self.assertIn("| E | 2 | 2 | 3 | 2 |", result)
        self.assertIn("reuses line `b` field", result)
        self.assertIn("added, reuses line `a` field", result)
        self.assertIn("p1 field 2 → — · removed", result)
        self.assertEqual(result, review(2025, 2026, old, new))

    def test_same_field_number_does_not_imply_same_widget(self):
        changed = self.first._replace(name="NewName", rectangle=(10, 20, 60, 35), flags=2, limit=8, alignment=0)
        result = review(2025, 2026, {"K1": {"a": self.first}}, {"K1": {"a": changed}})
        self.assertIn("PDF name, position or size, flags, length limit, alignment", result)
        self.assertIn("| K1 | 1 | 1 | 1 | 0 |", result)

    def test_whole_forms_and_unchanged_review(self):
        cells = {"a": self.first}
        result = review(2025, 2026, {"E": cells, "A": cells}, {"E": cells, "B": cells})
        self.assertIn("`A` has mappings only in 2025", result)
        self.assertIn("`B` has mappings only in 2026", result)
        self.assertIn("| E | 1 | 1 | 0 | 0 |", result)
        self.assertIn("Review the instructions", result)
        with self.assertRaises(ValueError):
            review(2026, 2025, {}, {})

    def test_reused_line_number_cannot_move_an_amount_to_a_different_row(self):
        centres = {"14": (2,540,150), "15": (2,540,162)}
        boxes = {(2,6): ("a", {"/Rect": [504,636,576,648]}),
                 (2,7): ("b", {"/Rect": [504,624,576,636]})}
        verify_boxes("1040", {"14": (2,6), "15": (2,7)}, boxes, centres)
        for wrong in ({"14": (2,7), "15": (2,6)}, {"14": (2,6)}):
            with self.assertRaises(ValueError):
                verify_boxes("1040", wrong, boxes, centres)
        with self.assertRaises(ValueError):
            verify_boxes("1040", {"14": (2,6), "15": (2,7)}, boxes, {**centres, "14": (1,540,150)})

    def test_rental_columns_and_summary_pages_are_year_specific(self):
        previous, current = load(2025)["E"], load(2026)["E"]
        self.assertEqual((1, 360, 480), previous["A13"])
        self.assertEqual((1, 360, 498), current["A13a"])
        self.assertEqual((1, 533, 510), current["C13b"])
        self.assertEqual((1, 2), (previous["26"][0], current["26"][0]))
        self.assertEqual((2, 3), (previous["41"][0], current["41"][0]))
        self.assertEqual((2, 533, 366), current["PDk"])

    def test_invalid_landmarks_do_not_reduce_coverage(self):
        row = {"page":1, "rows":{"1":350}, "columns":{"A*":360}}
        for groups in ([row,row], [{**row,"columns":{"A*":360,"B*":360}}],
                       [{**row,"rows":{}}], [{**row,"columns":{"A":360}}]):
            with self.assertRaises(ValueError):
                expand(groups)

    def test_unpinned_file_refused_before_parsing(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "fake.pdf"
            path.write_bytes(b"unverified")
            with self.assertRaisesRegex(ValueError, "Unreviewed edition"):
                tool["read_cells"](path, "0" * 64, "E", {})

    def test_previous_review_notes_preserved(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "review" / "checklist.md"
            tool["save_review"](path, "Completed review")
            with self.assertRaises(FileExistsError):
                tool["save_review"](path, "New checklist")
            self.assertEqual(path.read_text(), "Completed review")


if __name__ == "__main__":
    unittest.main()
