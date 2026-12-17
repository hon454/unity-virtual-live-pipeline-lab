"""net_check_table.py(이슈 #189): 디렉터 로그를 net_impair.py의 표시로 나눠 프리셋별 표를 만든다."""

import csv
import io
import re
import tempfile
import unittest
from pathlib import Path

import net_check_table
import net_impair

ROOT = Path(__file__).resolve().parents[2]
T = 1_700_000_000.0


def row(end, window=1.0, frames=30, samples=30, mean=60.0, peak=70.0, received=30, discarded=0, late=0, skipped=0,
        reordered=0, filled=0, depth_mean=2.0, depth_max=3, stalled=0, floor=30.0, delay=66.67, lag=96.67):
    values = [f"{end:.3f}", "1000.0", f"{window:.3f}", frames, samples,
              "" if mean is None else mean, "" if peak is None else peak, received, discarded, late, skipped,
              reordered, filled, depth_mean, depth_max, stalled, floor, delay, lag]
    return ",".join(str(v) for v in values)


def write_log(path, lines):
    path.write_text(",".join(net_check_table.LOG_COLUMNS) + "\n" + "\n".join(lines) + "\n", encoding="utf-8")


def write_marks(path, marks):
    path.write_text(net_impair.MARKS_HEADER + "\n" + "".join(f"{w:.3f},{a},{p}\n" for w, a, p in marks),
                    encoding="utf-8")


class HeaderTests(unittest.TestCase):
    def test_log_columns_match_the_csharp_header(self):
        source = (ROOT / "Assets/VirtualLive/Network/NetCheckLog.cs").read_text(encoding="utf-8")
        match = re.search(r"public const string Header =\s*((?:\"[^\"]*\"\s*\+?\s*)+);", source)
        self.assertIsNotNone(match)
        header = "".join(re.findall(r"\"([^\"]*)\"", match.group(1)))
        self.assertEqual(tuple(header.split(",")), net_check_table.LOG_COLUMNS)

    def test_wrong_header_is_refused(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "log.csv"
            path.write_text("a,b\n1,2\n")
            with self.assertRaises(ValueError):
                net_check_table.read_log(path)


class SplitTests(unittest.TestCase):
    """로그: T부터 1초 창 100개. 표시: lan(T+10), bad(T+50), off(T+90)."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        lines = []
        for k in range(1, 101):
            end = T + k
            if end <= T + 50:
                lines.append(row(end, mean=40.0, peak=45.0))
            else:
                # bad: 지연이 크고, 늦음·건너뜀이 있고, T+70~72 창에 끊김이 있다
                stalled = 10 if 70 < k <= 72 else 0
                lines.append(row(end, mean=200.0 if k % 2 else 220.0, peak=260.0 + k, received=28, late=1,
                                 skipped=3, reordered=1, depth_mean=5.0, depth_max=8, stalled=stalled,
                                 samples=20 if stalled else 30, delay=66.67, floor=150.0, lag=216.67))
        self.log = self.tmp / "net.csv"
        write_log(self.log, lines + ["1700000101.000,1,2"])  # 끝에 잘린 줄
        self.marks = self.tmp / "marks.csv"
        write_marks(self.marks, [(T - 500, "on", "wifi"), (T - 400, "off", ""),  # 로그 앞: 버린다
                                 (T + 10, "on", "lan"), (T + 50, "on", "bad"), (T + 90, "off", "")])

    def build(self, **kw):
        rows = net_check_table.read_log(self.log)
        marks = net_check_table.read_marks(self.marks)
        return net_check_table.build(rows, marks, **kw)

    def test_each_on_mark_is_a_segment_after_the_settle_time(self):
        results = self.build(settle=5.0)
        self.assertEqual([r["preset"] for r in results], ["lan", "bad"])
        lan, bad = results
        self.assertEqual(lan["windows"], 35)  # T+15 ~ T+50
        self.assertEqual(bad["windows"], 35)  # T+55 ~ T+90
        self.assertEqual(lan["impairment"], "20 ms ±5 ms, 잃음 0%")
        self.assertEqual(bad["impairment"], "150 ms ±50 ms, 잃음 5%")

    def test_values(self):
        lan, bad = self.build(settle=5.0)
        self.assertEqual(lan["latency_mean_ms"], 40.0)
        self.assertEqual(lan["latency_max_ms"], 45.0)
        self.assertEqual(lan["late"], 0)
        self.assertEqual(lan["stall_spots_s"], [])
        self.assertEqual(bad["received"], 28 * 35)
        self.assertEqual(bad["late"], 35)
        self.assertEqual(bad["lost_estimate"], 2 * 35)
        self.assertEqual(bad["latency_max_ms"], 260.0 + 90)
        self.assertEqual(bad["depth_mean"], 5.0)
        self.assertEqual(bad["depth_max"], 8)
        self.assertEqual(bad["stalled_frames"], 20)
        self.assertEqual(bad["stall_spots_s"], [15, 16])  # 창 T+70~71, T+71~72, 구간 시작 T+55부터
        self.assertEqual(bad["transit_floor_ms"], 150.0)
        self.assertEqual(bad["playout_delay_ms"], 66.7)
        # 표본 수로 가중: 끊긴 두 창은 20개
        rows = [r for r in net_check_table.read_log(self.log) if T + 55 <= r["wall_time"] - 1 and r["wall_time"] <= T + 90]
        expected = sum(r["latency_mean_ms"] * r["latency_samples"] for r in rows) / sum(r["latency_samples"] for r in rows)
        self.assertAlmostEqual(bad["latency_mean_ms"], round(expected, 1))

    def test_length_limits_each_segment(self):
        lan, bad = self.build(settle=5.0, length=30.0)
        self.assertEqual(lan["windows"], 30)
        self.assertEqual(bad["windows"], 30)

    def test_repeated_preset_gets_a_number(self):
        write_marks(self.marks, [(T + 10, "on", "lan"), (T + 40, "off", ""), (T + 50, "on", "lan"), (T + 90, "off", "")])
        self.assertEqual([r["preset"] for r in self.build()], ["lan", "lan (2)"])

    def test_last_on_without_off_runs_to_the_end_of_the_log(self):
        write_marks(self.marks, [(T + 80, "on", "wifi")])
        (wifi,) = self.build(settle=5.0)
        self.assertEqual(wifi["windows"], 15)

    def test_empty_latency_cells_are_skipped(self):
        write_log(self.log, [row(T + k, mean=None, peak=None, samples=0) for k in range(1, 20)])
        write_marks(self.marks, [(T, "on", "none")])
        (none,) = self.build(settle=0.0)
        self.assertIsNone(none["latency_mean_ms"])
        self.assertIsNone(none["latency_max_ms"])
        self.assertIn("| none |", net_check_table.markdown([none], "x", []))

    def test_main_writes_markdown_and_csv(self):
        out_dir = self.tmp / "out"
        lines = []
        code = net_check_table.main(["--log", str(self.log), "--marks", str(self.marks), "--label", "smoke",
                                     "--device", "test mac", "--out-dir", str(out_dir)], out=lines.append, now=lambda: T)
        self.assertEqual(code, 0)
        table = (out_dir / "results.md").read_text(encoding="utf-8")
        self.assertIn("# 흔들림 확인: smoke", table)
        self.assertIn("- 기기: test mac", table)
        self.assertIn("| bad | 150 ms ±50 ms, 잃음 5% |", table)
        self.assertIn("+15, +16", table)
        self.assertTrue(table.splitlines()[-3].endswith("|  |"), "the human fills the last column")
        with (out_dir / "results.csv").open(encoding="utf-8") as f:
            records = list(csv.DictReader(f))
        self.assertEqual([r["preset"] for r in records], ["lan", "bad"])
        self.assertEqual(records[1]["stall_spots_s"], "15 16")
        self.assertEqual(tuple(records[0].keys()), net_check_table.RESULT_COLUMNS)

    def test_main_without_segments_explains(self):
        write_marks(self.marks, [])
        lines = []
        code = net_check_table.main(["--log", str(self.log), "--marks", str(self.marks), "--label", "x",
                                     "--out-dir", str(self.tmp / "o")], out=lines.append)
        self.assertEqual(code, 1)
        self.assertIn("net_impair.py on", lines[-1])

    def test_main_missing_file(self):
        lines = []
        code = net_check_table.main(["--log", str(self.tmp / "none.csv"), "--marks", str(self.marks), "--label", "x"],
                                    out=lines.append)
        self.assertEqual(code, 1)
        self.assertIn("읽지 못했다", lines[-1])


if __name__ == "__main__":
    unittest.main()
