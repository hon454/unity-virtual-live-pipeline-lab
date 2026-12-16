import json
import math
import os
import tempfile
import unittest
from unittest import mock

import bvh_reader
import bvh_udp_sender as sender_mod
import joint_stream
import sender_faults
from tests.test_bvh_udp_sender import collect, frames_of

CLIP = sender_mod.DEFAULT_CLIPS[0]
INTERVAL = 1 / 30


def short_clip():
    return bvh_reader.load(CLIP)


def run_with_faults(clip, frames, seed, dropout=None, occlusions=(), jitters=()):
    """결함을 넣고 frames개를 만든다. (받은 프레임, 로그 줄)을 돌려준다."""
    lines = []
    stream = sender_mod.ClipStream(clip, "test")
    skeletons = {stream.skeleton.skeleton_id: [j.name for j in stream.skeleton.joints]}
    tick = iter(range(10 ** 9))
    log = sender_faults.FaultLog(lines.append, lambda: next(tick))
    stages = sender_faults.build_stages(dropout, list(occlusions), seed, INTERVAL, skeletons, log=log,
                                        jitters=list(jitters))
    log.config(seed, stages)
    s, packets, clock = collect([clip], stages=stages)
    s.run(max_frames=frames)
    log.close()
    return frames_of(packets), [json.loads(line) for line in lines]


def occluded(frame, names):
    return [names[i] for i, c in enumerate(frame.confidences) if c == 0]


LEFT_ARM = sender_faults.parse_occlusion("left-arm:0.2:0.5")
DROPOUT = (0.1, 0.5)


class DeterminismTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.clip = short_clip()
        cls.names = [j.name for j in cls.clip.joints]

    def signature(self, frames):
        return [(f.sequence, tuple(occluded(f, self.names))) for f in frames]

    def test_same_seed_same_frames_and_joints(self):
        a, log_a = run_with_faults(self.clip, 600, seed=7, dropout=DROPOUT, occlusions=[LEFT_ARM])
        b, log_b = run_with_faults(self.clip, 600, seed=7, dropout=DROPOUT, occlusions=[LEFT_ARM])
        self.assertEqual(self.signature(a), self.signature(b))
        self.assertEqual(log_a, log_b)  # 가짜 시계라 시각까지 같다
        self.assertLess(len(a), 600)  # 끊김이 실제로 들었다
        self.assertTrue(any(occluded(f, self.names) for f in a))

    def test_different_seed_differs(self):
        a, _ = run_with_faults(self.clip, 600, seed=7, dropout=DROPOUT, occlusions=[LEFT_ARM])
        b, _ = run_with_faults(self.clip, 600, seed=8, dropout=DROPOUT, occlusions=[LEFT_ARM])
        self.assertNotEqual(self.signature(a), self.signature(b))

    def test_dropout_frames_do_not_depend_on_other_faults(self):
        # 가림을 더해도 끊김이 드는 프레임은 같다(단계마다 따로 난수를 쓴다)
        a, _ = run_with_faults(self.clip, 600, seed=3, dropout=DROPOUT)
        b, _ = run_with_faults(self.clip, 600, seed=3, dropout=DROPOUT, occlusions=[LEFT_ARM])
        self.assertEqual([f.sequence for f in a], [f.sequence for f in b])

    def test_default_has_no_faults(self):
        self.assertEqual(sender_faults.build_stages(None, [], 0, INTERVAL, {}), [])
        s, packets, clock = collect([self.clip])
        s.run(max_frames=60)
        frames = frames_of(packets)
        self.assertEqual([f.sequence for f in frames], list(range(60)))
        self.assertTrue(all(c == 1.0 for f in frames for c in f.confidences))

    def test_rate_roughly_matches(self):
        frames, log = run_with_faults(self.clip, 9000, seed=1, dropout=(0.1, 0.5))
        dropped = 9000 - len(frames)
        self.assertAlmostEqual(dropped / 9000, 0.1, delta=0.03)


class DropoutTests(unittest.TestCase):
    def test_gaps_skip_sequence_and_match_log(self):
        frames, log = run_with_faults(short_clip(), 900, seed=5, dropout=DROPOUT)
        received = {f.sequence for f in frames}
        missing = sorted(set(range(900)) - received)
        self.assertTrue(missing)
        segments = [r for r in log if r["type"] == "fault"]
        logged = sorted(seq for r in segments
                        for seq in range(r["first_sequence"], r["last_sequence"] + 1))
        self.assertEqual(missing, logged)
        for r in segments:
            self.assertEqual(r["kind"], "dropout")
            self.assertEqual(r["joints"], [])
            if not r.get("open"):
                self.assertEqual(r["frames"], 15)  # 0.5초 x 30 fps
            self.assertEqual(r["frames"], r["last_sequence"] - r["first_sequence"] + 1)
            self.assertLessEqual(r["start_micros"], r["end_micros"])


class OcclusionTests(unittest.TestCase):
    def test_group_confidence_zero_rotation_still_sent(self):
        clip = short_clip()
        names = [j.name for j in clip.joints]
        frames, log = run_with_faults(clip, 900, seed=2, occlusions=[LEFT_ARM])
        self.assertEqual(len(frames), 900)  # 가림은 프레임을 버리지 않는다
        clean, _ = run_with_faults(clip, 900, seed=2)
        hidden = [f for f in frames if occluded(f, names)]
        self.assertTrue(hidden)
        for f in hidden:
            self.assertEqual(occluded(f, names), ["UpperArm_L", "LowerArm_L", "Hand_L"])
            reference = clean[f.sequence]
            for got, want in zip(f.rotations, reference.rotations):
                for g, w in zip(got, want):
                    self.assertAlmostEqual(g, w, places=6)
        segments = [r for r in log if r["type"] == "fault"]
        logged = sorted(seq for r in segments
                        for seq in range(r["first_sequence"], r["last_sequence"] + 1))
        self.assertEqual(logged, sorted(f.sequence for f in hidden))
        self.assertTrue(all(r["joints"] == ["UpperArm_L", "LowerArm_L", "Hand_L"] for r in segments))

    def test_confidence_zero_survives_encoding(self):
        clip = short_clip()
        frames, _ = run_with_faults(clip, 300, seed=2, occlusions=[LEFT_ARM])
        hidden = next(f for f in frames if 0.0 in f.confidences)
        decoded = joint_stream.decode(joint_stream.encode_frame(hidden))
        self.assertEqual(decoded.confidences, hidden.confidences)

    def test_joint_names_with_plus(self):
        group, joints, rate, seconds = sender_faults.parse_occlusion("Neck+Head:0.3:1")
        self.assertEqual((group, joints, rate, seconds), ("Neck+Head", ("Neck", "Head"), 0.3, 1.0))

    def test_unknown_joint_is_rejected(self):
        stream = sender_mod.ClipStream(short_clip(), "t")
        skeletons = {stream.skeleton.skeleton_id: [j.name for j in stream.skeleton.joints]}
        with self.assertRaises(ValueError):
            sender_faults.Occlusion(("Tail",), 0.1, 1.0, INTERVAL, skeletons)


def angle_between(a, b):
    """두 쿼터니언 사이의 회전각(도)."""
    dot = abs(sum(x * y for x, y in zip(a, b)))
    return math.degrees(2 * math.acos(min(1.0, dot)))


ALL_JITTER = sender_faults.parse_jitter("all:2")


class JitterTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.clip = short_clip()
        cls.names = [j.name for j in cls.clip.joints]
        cls.clean, _ = run_with_faults(cls.clip, 300, seed=0)

    def test_same_seed_same_noise(self):
        a, log_a = run_with_faults(self.clip, 300, seed=7, jitters=[ALL_JITTER])
        b, log_b = run_with_faults(self.clip, 300, seed=7, jitters=[ALL_JITTER])
        self.assertEqual([f.rotations for f in a], [f.rotations for f in b])
        self.assertEqual(log_a, log_b)
        c, _ = run_with_faults(self.clip, 300, seed=8, jitters=[ALL_JITTER])
        self.assertNotEqual([f.rotations for f in a], [f.rotations for f in c])

    def test_zero_degrees_keeps_original(self):
        zero = sender_faults.parse_jitter("all:0")
        frames, log = run_with_faults(self.clip, 300, seed=7, jitters=[zero])
        self.assertEqual([f.rotations for f in frames], [f.rotations for f in self.clean])
        self.assertEqual(log[0]["faults"], [])  # 세기 0은 단계를 만들지 않는다
        # 단계를 직접 만들어도 세기 0이면 회전이 그대로다
        stream = sender_mod.ClipStream(self.clip, "test")
        skeletons = {stream.skeleton.skeleton_id: self.names}
        stage = sender_faults.Jitter(("all",), 0.0, INTERVAL, skeletons, seed=7)
        s, packets, _ = collect([self.clip], stages=[stage])
        s.run(max_frames=300)
        self.assertEqual([f.rotations for f in frames_of(packets)],
                         [f.rotations for f in self.clean])

    def test_rms_angle_matches_degrees_and_confidence_untouched(self):
        frames, _ = run_with_faults(self.clip, 300, seed=3, jitters=[sender_faults.parse_jitter("all:4")])
        angles = [angle_between(q, r) for f, g in zip(frames, self.clean)
                  for q, r in zip(f.rotations, g.rotations)]
        rms = math.sqrt(sum(a * a for a in angles) / len(angles))
        self.assertAlmostEqual(rms, 4.0, delta=0.2)
        self.assertTrue(all(c == 1.0 for f in frames for c in f.confidences))
        for f, g in zip(frames, self.clean):  # 단위 회전을 곱하므로 길이가 그대로다(패킷은 float32)
            for q, r in zip(f.rotations, g.rotations):
                self.assertAlmostEqual(sum(x * x for x in q), sum(x * x for x in r), places=6)

    def test_group_only_touches_its_joints(self):
        jitter = sender_faults.parse_jitter("left-arm:5")
        frames, _ = run_with_faults(self.clip, 60, seed=1, jitters=[jitter])
        arm = set(sender_faults.JOINT_GROUPS["left-arm"])
        for f, g in zip(frames, self.clean):
            for name, q, r in zip(self.names, f.rotations, g.rotations):
                if name in arm:
                    self.assertNotEqual(q, r)
                else:
                    self.assertEqual(q, r)

    def test_noise_is_right_multiplied_in_joint_frame(self):
        stream = sender_mod.ClipStream(self.clip, "test")
        skeletons = {stream.skeleton.skeleton_id: self.names}
        stage = sender_faults.Jitter(("Hips",), 3.0, INTERVAL, skeletons, seed=5)
        noise_rng = sender_faults._rng(5, "jitter-noise", 0)
        sigma = math.radians(3.0) / math.sqrt(3.0)
        clean = self.clean[0]
        out = stage(joint_stream.Frame(clean.source_id, clean.skeleton_id, 0, 0, clean.root_position,
                                       list(clean.rotations), list(clean.confidences)))[0]
        noise = sender_faults._rotation_vector_quat(*(noise_rng.gauss(0.0, sigma) for _ in range(3)))
        i = self.names.index("Hips")
        expected = sender_faults._quat_mul(clean.rotations[i], noise)
        for x, y in zip(out.rotations[i], expected):
            self.assertAlmostEqual(x, y, places=12)

    def test_jitter_log_and_other_faults_unchanged(self):
        base, base_log = run_with_faults(self.clip, 600, seed=7, dropout=DROPOUT, occlusions=[LEFT_ARM])
        both, log = run_with_faults(self.clip, 600, seed=7, dropout=DROPOUT, occlusions=[LEFT_ARM],
                                    jitters=[ALL_JITTER, sender_faults.parse_jitter("head:6:0.2:0.5")])
        sig = lambda fs: [(f.sequence, tuple(occluded(f, self.names))) for f in fs]
        self.assertEqual(sig(both), sig(base))  # 떨림을 더해도 끊김·가림 위치는 같다
        self.assertEqual(log[0]["faults"][0], {"kind": "jitter", "group": "all", "joints": ["all"],
                                               "degrees": 2.0,
                                               "distribution": "gaussian-rotation-vector-rms"})
        self.assertEqual(log[0]["faults"][1]["frames"], 15)
        jitter = [r for r in log[1:] if r["kind"] == "jitter"]
        always = [r for r in jitter if r["joints"] == ["all"]]
        self.assertEqual(len(always), 1)  # 내내 떨리면 열린 구간 하나
        self.assertTrue(always[0]["open"])
        self.assertEqual(always[0]["degrees"], 2.0)
        self.assertEqual(always[0]["frames"], 600)  # 끊긴 프레임도 떨림 단계는 지난다
        head = [r for r in jitter if r["joints"] == ["Neck", "Head"]]
        self.assertGreater(len(head), 1)
        self.assertTrue(all(r["degrees"] == 6.0 for r in head))
        # 머리만 구간으로 떨게 하면, 로그 구간 안의 프레임에서만 목 회전이 원래 값과 다르다
        head_only, head_log = run_with_faults(self.clip, 600, seed=7, dropout=DROPOUT,
                                              occlusions=[LEFT_ARM],
                                              jitters=[sender_faults.parse_jitter("head:6:0.2:0.5")])
        inside = {s for r in head_log[1:] if r["kind"] == "jitter"
                  for s in range(r["first_sequence"], r["last_sequence"] + 1)}
        self.assertTrue(inside)
        neck = self.names.index("Neck")
        base_by_seq = {f.sequence: f for f in base}
        for f in head_only:
            changed = f.rotations[neck] != base_by_seq[f.sequence].rotations[neck]
            self.assertEqual(changed, f.sequence in inside, f.sequence)


class LogTests(unittest.TestCase):
    def test_config_line_and_open_segment(self):
        lines = []
        log = sender_faults.FaultLog(lines.append, lambda: 42)
        stage = sender_faults.Dropout(0.5, 1.0, INTERVAL, seed=0, log=log)
        log.config(0, [stage])
        log.mark("k", "dropout", 10, [])
        log.close()
        records = [json.loads(line) for line in lines]
        self.assertEqual(records[0], {"type": "config", "format": 1, "seed": 0,
                                      "faults": [{"kind": "dropout", "rate": 0.5,
                                                  "seconds": 1.0, "frames": 30}]})
        self.assertTrue(records[1]["open"])
        self.assertEqual(log.segments, 1)


class ParseTests(unittest.TestCase):
    def test_bad_values(self):
        for text in ("0.1", "1.0:0.5", "-0.1:0.5", "0.1:0", "x:1"):
            with self.assertRaises(ValueError, msg=text):
                sender_faults.parse_dropout(text)
        for text in ("left-arm:0.1", ":0.1:1", "left-arm:1:1"):
            with self.assertRaises(ValueError, msg=text):
                sender_faults.parse_occlusion(text)
        for text in ("all", "all:2:0.1", ":2", "all:-1", "all:181", "all:nan", "all:2:1:1", "all:2:0.1:0"):
            with self.assertRaises(ValueError, msg=text):
                sender_faults.parse_jitter(text)
        self.assertEqual(sender_faults.parse_jitter("Neck+Head:3:0.1:1"),
                         ("Neck+Head", ("Neck", "Head"), 3.0, 0.1, 1.0))


class CliTests(unittest.TestCase):
    def test_fault_options_reach_sender_and_log_file(self):
        with tempfile.TemporaryDirectory() as tmp, \
             mock.patch.object(sender_mod, "UdpTransport"), \
             mock.patch.object(sender_mod.Sender, "run") as run, \
             mock.patch("builtins.print"):
            path = os.path.join(tmp, "faults.jsonl")
            created = []
            original = sender_mod.Sender.__init__

            def spy(self, *args, **kwargs):
                created.append(kwargs.get("stages"))
                original(self, *args, **kwargs)

            with mock.patch.object(sender_mod.Sender, "__init__", spy):
                sender_mod.main(["--clip", str(CLIP), "--seed", "7", "--fault-dropout", "0.05:0.5",
                                 "--fault-occlusion", "left-arm:0.1:1.0", "--fault-jitter", "all:2",
                                 "--fault-log", path])
            with open(path, encoding="utf-8") as f:
                config = json.loads(f.readline())
        stages = created[0]
        self.assertEqual([type(s).__name__ for s in stages], ["Jitter", "Occlusion", "Dropout"])
        self.assertEqual(config["seed"], 7)
        self.assertEqual([f["kind"] for f in config["faults"]], ["jitter", "occlusion", "dropout"])
        run.assert_called_once()

    def test_no_fault_options_keep_pass_through(self):
        with mock.patch.object(sender_mod, "UdpTransport"), \
             mock.patch.object(sender_mod.Sender, "run"), \
             mock.patch("builtins.print"):
            created = []
            original = sender_mod.Sender.__init__

            def spy(self, *args, **kwargs):
                original(self, *args, **kwargs)
                created.append(self.stages)

            with mock.patch.object(sender_mod.Sender, "__init__", spy):
                sender_mod.main(["--clip", str(CLIP)])
        self.assertEqual([type(s).__name__ for s in created[0]], ["PassThrough"])

    def test_bad_fault_option_exits(self):
        with mock.patch("sys.stderr"), mock.patch("builtins.print"):
            with self.assertRaises(SystemExit):
                sender_mod.main(["--fault-dropout", "2:1"])
            with self.assertRaises(SystemExit):
                sender_mod.main(["--clip", str(CLIP), "--fault-occlusion", "Tail:0.1:1"])
            with self.assertRaises(SystemExit):
                sender_mod.main(["--clip", str(CLIP), "--fault-jitter", "Tail:2"])
            with self.assertRaises(SystemExit):
                sender_mod.main(["--fault-jitter", "all:-2"])


if __name__ == "__main__":
    unittest.main()
