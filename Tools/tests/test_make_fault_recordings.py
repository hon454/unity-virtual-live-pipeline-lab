import json
import struct
import tempfile
import unittest
from pathlib import Path

import compare_cleanup
import joint_stream
import make_fault_recordings as faults

START, COUNT = 2560, 150  # 기본 시드에서 끊김 2575~2604와 가림 2640~2684가 든다


def split_packets(data):
    packets = []
    offset = 0
    while offset < len(data):
        (length,) = struct.unpack_from("<H", data, offset)
        offset += 2
        packets.append(data[offset : offset + length])
        offset += length
    return packets


def frames_of(data):
    packets = split_packets(data)
    assert joint_stream.peek_type(packets[0]) == joint_stream.TYPE_SKELETON
    return [joint_stream.decode(p) for p in packets[1:]]


def segments(lines):
    return [(r["kind"], r["first_sequence"], r["last_sequence"])
            for r in map(json.loads, lines) if r["type"] == "fault"]


class FaultRecordingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.out = {kind: faults.record(faults.DEFAULT_CLIP, kind, faults.DEFAULT_SEED, START, COUNT)
                   for kind in faults.KINDS}

    def test_none_has_every_sequence_with_t0_from_the_sequence(self):
        frames = frames_of(self.out["none"][0])
        self.assertEqual([f.sequence for f in frames], list(range(START, START + COUNT)))
        self.assertEqual([f.t0_micros for f in frames], [s * faults.FRAME_TIME_MICROS for s in range(START, START + COUNT)])
        self.assertEqual(segments(self.out["none"][1]), [])

    def test_dropout_leaves_out_the_logged_sequences(self):
        data, lines, count = self.out["dropout"]
        sequences = {f.sequence for f in frames_of(data)}
        dropped = [s for s in range(START, START + COUNT) if s not in sequences]
        self.assertEqual(segments(lines), [("dropout", 2575, 2604)])
        self.assertEqual(dropped, list(range(2575, 2605)))
        self.assertEqual(count, COUNT - 30)

    def test_occlusion_zeroes_confidence_and_keeps_the_rest_of_the_original(self):
        original = {f.sequence: f for f in frames_of(self.out["none"][0])}
        frames = frames_of(self.out["occlusion"][0])
        self.assertEqual(segments(self.out["occlusion"][1]), [("occlusion", 2640, 2684)])
        for f in frames:
            self.assertEqual(f.rotations, original[f.sequence].rotations)
            self.assertEqual(min(f.confidences) == 0.0, 2640 <= f.sequence <= 2684, f.sequence)

    def test_mixed_has_the_same_fault_positions_as_each_kind(self):
        mixed = set(segments(self.out["mixed"][1]))
        single = set()
        for kind in ("dropout", "occlusion", "jitter"):
            single |= set(segments(self.out[kind][1]))
        self.assertEqual(mixed, single)

    def test_same_options_give_the_same_bytes(self):
        again = faults.record(faults.DEFAULT_CLIP, "mixed", faults.DEFAULT_SEED, START, COUNT)
        self.assertEqual(again, self.out["mixed"])

    def test_main_writes_manifest_and_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            faults.main(["--out-dir", tmp, "--start", str(START), "--count", "10", "--label", "t-1",
                         "--kinds", "none", "dropout"])
            manifest = json.loads((Path(tmp) / "manifest.json").read_text(encoding="utf-8"))
            self.assertEqual((manifest["start"], manifest["count"], manifest["label"]), (START, 10, "t-1"))
            for kind in ("none", "dropout"):
                self.assertTrue((Path(tmp) / f"{kind}.bytes").is_file())
                self.assertTrue((Path(tmp) / f"{kind}.faults.jsonl").is_file())


class CompareCleanupTests(unittest.TestCase):
    def test_unity_command_runs_only_the_comparison_test(self):
        command = compare_cleanup.unity_command("unity", Path("/r/results.xml"), Path("/r"))
        self.assertEqual(command, ["unity", "test", "--mode", "PlayMode", "--filter",
                                   "CleanupComparison_SeededFaults_WritesTable", "-o", "/r/results.xml", "/r"])

    def test_outcome_reads_nunit_counts(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "results.xml"
            self.assertIsNone(compare_cleanup.test_outcome(path))
            path.write_text('<test-run passed="1" failed="0" skipped="0"></test-run>', encoding="utf-8")
            self.assertEqual(compare_cleanup.test_outcome(path), (1, 0, 0))


if __name__ == "__main__":
    unittest.main()
