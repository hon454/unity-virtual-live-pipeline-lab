import re
import unittest

import plot_cleanup_compare as plot

MD_PATH = plot.DIR / "results.md"


def md_rows():
    """results.md 표 → {(결함, 설정): (떨림 RMS, 복귀 튐 칸)}"""
    rows = {}
    for line in MD_PATH.read_text(encoding="utf-8").splitlines():
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if len(cells) == 8 and cells[0] in plot.FAULTS:
            rows[(cells[0], cells[1])] = (cells[5], cells[6])
    return rows


class ChartMatchesTable(unittest.TestCase):
    def setUp(self):
        self.rows = plot.load()
        self.md = md_rows()
        self.svg = plot.svg(self.rows)
        self.labels = re.findall(r">([^<]+)</text>", self.svg)

    def test_every_fault_and_setting_is_in_both(self):
        keys = {(f, s) for f in plot.FAULTS for s, _ in plot.SETTINGS}
        self.assertEqual(keys, set(self.md))
        self.assertEqual(keys, set(self.rows))

    def test_rms_labels_match_results_md(self):
        for fault, values in plot.rms_series(self.rows):
            for (setting, _), v in zip(plot.SETTINGS, values):
                self.assertEqual(plot.rms_label(v), self.md[(fault, setting)][0], (fault, setting))

    def test_return_labels_match_results_md(self):
        faults = []
        for fault, reference, values in plot.return_series(self.rows):
            faults.append(fault)
            for (setting, _), v in zip(plot.SETTINGS, values):
                expected = f"{plot.return_label(v)} ({plot.return_label(reference)})"
                self.assertEqual(expected, self.md[(fault, setting)][1], (fault, setting))
        self.assertEqual(["끊김", "가림", "섞음"], faults)
        for fault in ("없음", "떨림"):
            for setting, _ in plot.SETTINGS:
                self.assertEqual("—", self.md[(fault, setting)][1])

    def test_svg_shows_each_value(self):
        for _, values in plot.rms_series(self.rows):
            for v in values:
                self.assertIn(plot.rms_label(v), self.labels)
        for _, reference, values in plot.return_series(self.rows):
            self.assertIn(f"원본 {plot.return_label(reference)}", self.labels)
            for v in values:
                self.assertIn(plot.return_label(v), self.labels)
        self.assertIn("원본 3239", self.labels)


if __name__ == "__main__":
    unittest.main()
