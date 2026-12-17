import csv
import json
import math
import shlex
import tempfile
import unittest
from pathlib import Path

import bvh_udp_sender
import joint_stream
import make_fault_recordings as faults
import measure_cleanup_latency as latency
import sender_faults

START, COUNT = 2560, 150  # 기본 시드에서 끊김 2575~2604와 가림 2640~2684가 든다


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


def live_frames(kind, start, count):
    """송신기 main과 같은 길(--start로 건너뛰고 --frames만큼 run)로 보낸 프레임."""
    playlist = bvh_udp_sender.build_playlist([faults.DEFAULT_CLIP], bvh_udp_sender.DEFAULT_SOURCE_ID)
    skeletons = {s.skeleton.skeleton_id: [j.name for j in s.skeleton.joints] for s in playlist.streams}
    drop, occlusions, jitters = faults.fault_options(kind, faults.DEFAULT_DROPOUT, faults.DEFAULT_OCCLUSION,
                                                     faults.DEFAULT_JITTER)
    stages = sender_faults.build_stages(drop, occlusions, faults.DEFAULT_SEED, playlist.streams[0].frame_time,
                                        skeletons, jitters=jitters)
    packets = []
    clock = FakeClock()
    sender = bvh_udp_sender.Sender(playlist, packets.append, stages=stages, clock=clock, sleep=clock.sleep,
                                   t0_clock=lambda: 0, spin=0.0)
    sender.skip(start)
    sender.run(max_frames=count)
    decoded = [joint_stream.decode(p) for p in packets]
    return decoded


def recorded_frames(kind, start, count):
    data, _, _ = faults.record(faults.DEFAULT_CLIP, kind, faults.DEFAULT_SEED, start, count)
    out, offset = [], 0
    while offset < len(data):
        length = int.from_bytes(data[offset:offset + 2], "little")
        out.append(joint_stream.decode(data[offset + 2:offset + 2 + length]))
        offset += 2 + length
    return [p for p in out if isinstance(p, joint_stream.Frame)]


class SenderSkipTests(unittest.TestCase):
    def test_skip_then_run_sends_the_same_frames_as_the_recording(self):
        # 실시간 측정의 입력이 비교표의 녹화와 같은 시퀀스, 같은 결함이다
        for kind in ("none", "mixed"):
            with self.subTest(kind=kind):
                live = live_frames(kind, START, COUNT)
                self.assertIsInstance(live[0], joint_stream.Skeleton, "skeleton first after skipping")
                live = [p for p in live if isinstance(p, joint_stream.Frame)]
                recorded = recorded_frames(kind, START, COUNT)
                self.assertEqual([f.sequence for f in live], [f.sequence for f in recorded])
                for a, b in zip(live, recorded):
                    self.assertEqual(a.confidences, b.confidences)
                    for qa, qb in zip(a.rotations, b.rotations):
                        for x, y in zip(qa, qb):
                            self.assertAlmostEqual(x, y, places=5)
                if kind == "mixed":
                    sequences = {f.sequence for f in live}
                    self.assertNotIn(2580, sequences, "the dropout 2575~2604 is in the live stream too")

    def test_main_rejects_negative_start_and_zero_frames(self):
        for argv in (["--start", "-1"], ["--frames", "0"]):
            with self.subTest(argv=argv), self.assertRaises(SystemExit):
                bvh_udp_sender.main(argv)


class PlanTests(unittest.TestCase):
    def plan(self, **kwargs):
        args = dict(label="t", port=39651, seed=faults.DEFAULT_SEED, start=faults.DEFAULT_START,
                    count=faults.DEFAULT_COUNT, warmup=2.0, target_fps=60, kinds=list(faults.KINDS),
                    settings=list(latency.SETTING_KEYS), clip=faults.DEFAULT_CLIP, out_dir=Path("/o"),
                    python="/usr/bin/python3")
        args.update(kwargs)
        return latency.build_plan(**args)

    def test_fifteen_combinations_in_fault_then_setting_order(self):
        plan = self.plan()
        self.assertEqual(len(plan["runs"]), 15)
        self.assertEqual([(r["fault"], r["setting"]) for r in plan["runs"][:4]],
                         [("none", "off"), ("none", "fill"), ("none", "filter"), ("dropout", "off")])
        flags = {r["setting"]: (r["cleanup"], r["smoothing"]) for r in plan["runs"]}
        self.assertEqual(flags, {"off": (False, False), "fill": (True, False), "filter": (True, True)})

    def test_sender_arguments_match_the_comparison_table(self):
        plan = self.plan()
        self.assertEqual((plan["seed"], plan["start"], plan["count"]), (24, 2450, 800))
        self.assertEqual(plan["warmupFrames"], 60)
        by = {(r["fault"], r["setting"]): shlex.split(r["arguments"]) for r in plan["runs"]}
        none = by[("none", "off")]
        self.assertIn("--port", none)
        self.assertEqual(none[none.index("--port") + 1], "39651")
        self.assertEqual(none[none.index("--start") + 1], "2390")
        self.assertEqual(none[none.index("--frames") + 1], "860")
        self.assertNotIn("--seed", none)
        mixed = by[("mixed", "filter")]
        self.assertEqual(mixed[mixed.index("--seed") + 1], "24")
        self.assertEqual(mixed[mixed.index("--fault-dropout") + 1], faults.DEFAULT_DROPOUT)
        self.assertEqual(mixed[mixed.index("--fault-occlusion") + 1], faults.DEFAULT_OCCLUSION)
        self.assertEqual(mixed[mixed.index("--fault-jitter") + 1], faults.DEFAULT_JITTER)
        jitter = by[("jitter", "fill")]
        self.assertNotIn("--fault-dropout", jitter)
        self.assertIn("--fault-jitter", jitter)

    def test_sender_parses_the_plan_arguments(self):
        # 테스트가 띄우는 명령이 송신기의 인자로 읽힌다(파서까지만, 보내지는 않는다)
        plan = self.plan()
        argv = shlex.split(plan["runs"][-1]["arguments"])[1:]
        parsed = {}

        class Stop(Exception):
            pass

        def fake_build(paths, source_id, **kwargs):
            parsed["clip"] = paths
            raise Stop

        original = bvh_udp_sender.build_playlist
        bvh_udp_sender.build_playlist = fake_build
        try:
            with self.assertRaises(Stop):
                bvh_udp_sender.main(argv)
        finally:
            bvh_udp_sender.build_playlist = original
        self.assertEqual(parsed["clip"], [faults.DEFAULT_CLIP])

    def test_warmup_never_starts_before_sequence_zero(self):
        self.assertEqual(self.plan(start=10)["warmupFrames"], 10)

    def test_dotnet_arguments_quote_spaces_and_quotes(self):
        text = latency.dotnet_arguments(["/a b/c.py", 'x"y', "end\\"])
        self.assertEqual(text, '"/a b/c.py" "x\\"y" "end\\\\"')
        self.assertEqual(shlex.split(text)[:2], ["/a b/c.py", 'x"y'])


class StatsTests(unittest.TestCase):
    def test_percentile_matches_linear_interpolation(self):
        values = list(range(1, 101))
        self.assertAlmostEqual(latency.percentile(values, 95), 95.05)
        self.assertEqual(latency.percentile([3.0], 95), 3.0)
        self.assertAlmostEqual(latency.percentile([4, 1, 3, 2], 50), 2.5)

    def test_stats_mean_p95_max_count(self):
        mean, p95, peak, n = latency.stats([1.0, 2.0, 3.0, 10.0])
        self.assertAlmostEqual(mean, 4.0)
        self.assertAlmostEqual(p95, 3.0 + 7.0 * 0.85)
        self.assertEqual((peak, n), (10.0, 4))
        mean, p95, peak, n = latency.stats([])
        self.assertTrue(math.isnan(mean) and math.isnan(p95) and math.isnan(peak))
        self.assertEqual(n, 0)


class TableTests(unittest.TestCase):
    def test_summarize_and_write_from_test_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            plan = latency.build_plan("run-1", 39651, 24, 2450, 3, 0, 60, ["none", "dropout"], ["off", "fill"],
                                      faults.DEFAULT_CLIP, out, python="python3")
            with open(out / "runs.csv", "w", newline="", encoding="utf-8") as f:
                w = csv.writer(f)
                w.writerow(["fault", "setting", "samples", "filled_frames", "outside_frames", "overflow",
                            "unity_frames", "seconds", "unity_fps", "sender_exit"])
                for r in plan["runs"]:
                    filled = 4 if (r["fault"], r["setting"]) == ("dropout", "fill") else 0
                    w.writerow([r["fault"], r["setting"], 3, filled, 0, 0, 60, 1.0, 60.0, 0])
            for r in plan["runs"]:
                rows = "sequence,t1,t2,latency_ms\n2450,1.0,1.002,2\n2451,1.1,1.104,4\n2452,1.2,1.206,6\n"
                if r["fault"] == "dropout" and r["setting"] == "off":
                    rows = "sequence,t1,t2,latency_ms\n"
                (out / r["samples"]).write_text(rows, encoding="utf-8")

            rows = latency.summarize(plan, out)
            self.assertEqual(rows[0]["samples"], 3)
            self.assertAlmostEqual(rows[0]["mean_ms"], 4.0)
            self.assertAlmostEqual(rows[0]["max_ms"], 6.0)
            self.assertEqual(rows[2]["samples"], 0)
            self.assertEqual(rows[3]["filled"], 4)

            conds = latency.conditions(plan, "batch", 600, device="CPU X", when="2026-12-16 10:00")
            table = latency.markdown(plan, rows, conds)
            self.assertIn("- 실행 라벨: run-1", table)
            self.assertIn("- 기기: CPU X", table)
            self.assertIn("시퀀스 2450~2452", table)
            self.assertIn("| 없음 | 끔 | 4.00 | 5.80 | 6.00 | 3 | 0 | 60.0 |", table)
            self.assertIn("| 끊김 | 끔 | — | — | — | 0 | 0 | 60.0 |", table)

            latency.write_csv(out / "results.csv", plan, rows)
            with open(out / "results.csv", encoding="utf-8") as f:
                lines = list(csv.DictReader(f))
            self.assertEqual(lines[0]["label"], "run-1")
            self.assertEqual(lines[0]["p95_ms"], "5.8000")


class MainTests(unittest.TestCase):
    def test_unity_command_runs_only_the_measurement_test(self):
        command = latency.unity_command("unity", Path("/r/results.xml"), Path("/r"))
        self.assertEqual(command, ["unity", "test", "--mode", "PlayMode", "--filter",
                                   "CleanupLatency_LiveSender_RecordsSamples", "-o", "/r/results.xml", "/r"])

    def test_main_writes_plan_for_the_test_and_removes_it_after(self):
        seen = {}
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        out_dir = Path(tmp.name)

        def fake_run(command, cwd, check):
            plan_path = out_dir / "plan.json"
            seen["plan"] = json.loads(plan_path.read_text(encoding="utf-8"))
            seen["command"] = command

        lines = []
        code = latency.main(["--label", "unit", "--port", "39652", "--kinds", "none", "--settings", "off"],
                            run=fake_run, out=lines.append, find_cli=lambda: "unity", out_dir=out_dir)
        if "plan" not in seen:
            self.skipTest("prerequisites missing: " + " / ".join(lines))
        self.assertEqual(code, 1, "no results.xml: reported as not finished")
        self.assertEqual(seen["plan"]["port"], 39652)
        self.assertEqual(len(seen["plan"]["runs"]), 1)
        self.assertFalse((out_dir / "plan.json").exists())

    def test_port_must_be_valid(self):
        with self.assertRaises(SystemExit):
            latency.main(["--label", "x", "--port", "0"], run=None, out=lambda *_: None, find_cli=lambda: "unity")


if __name__ == "__main__":
    unittest.main()
