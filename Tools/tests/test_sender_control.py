import json
import os
import socket
import tempfile
import unittest
from unittest import mock

import bvh_reader
import bvh_udp_sender as sender_mod
import sender_control
import sender_faults
from tests.test_bvh_udp_sender import collect, frames_of

CLIP = sender_mod.DEFAULT_CLIPS[0]
INTERVAL = 1 / 30
SEED = 24
FRAMES = 900


class ScriptedControl:
    """정해진 시퀀스에 켜고 끈다. ControlServer.poll과 같은 자리(프레임을 만들기 직전)에서 불린다."""

    def __init__(self, switch, script):
        self.switch = switch
        self.script = sorted(script)  # [(sequence, kind, on)]
        self.polled = []

    def poll(self, sequence):
        self.polled.append(sequence)
        for seq, kind, on in self.script:
            if seq == sequence:
                self.switch.set(kind, on, sequence)
        return 0


def stages_for(clip, seed, log=None, initially_on=sender_control.KINDS):
    stream = sender_mod.ClipStream(clip, "test")
    skeletons = {stream.skeleton.skeleton_id: [j.name for j in stream.skeleton.joints]}
    dropout, occlusions, jitters, _ = sender_control.with_defaults(None, [], [])
    stages = sender_faults.build_stages(dropout, occlusions, seed, INTERVAL, skeletons, log=log,
                                        jitters=jitters)
    for s in stages:
        s.enabled = s.kind in initially_on
    return stages


def run(clip, seed, script=(), initially_on=sender_control.KINDS, frames=FRAMES):
    """기본 세기의 세 결함으로 frames개를 보낸다. (패킷 바이트, 받은 프레임, 로그 줄)."""
    lines = []
    tick = iter(range(10 ** 9))
    log = sender_faults.FaultLog(lines.append, lambda: next(tick))
    stages = stages_for(clip, seed, log, initially_on)
    switch = sender_control.FaultSwitch(stages, log=log)
    control = ScriptedControl(switch, script)
    s, packets, _ = collect([clip], stages=stages, control=control)
    s.run(max_frames=frames)
    log.close()
    return packets, frames_of(packets), [json.loads(line) for line in lines]


def by_sequence(frames):
    return {f.sequence: f for f in frames}


TOGGLES = [(100, "dropout", False), (150, "jitter", False), (300, "occlusion", False),
           (420, "dropout", True), (500, "jitter", True), (640, "occlusion", True)]


class ReproducibilityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.clip = bvh_reader.load(CLIP)

    def test_same_seed_same_toggles_same_bytes(self):
        a, _, log_a = run(self.clip, SEED, TOGGLES)
        b, _, log_b = run(self.clip, SEED, TOGGLES)
        self.assertEqual(a, b)
        self.assertEqual(log_a, log_b)

    def test_different_toggle_timing_differs(self):
        a, _, _ = run(self.clip, SEED, TOGGLES)
        shifted = [(seq + 1 if kind == "jitter" else seq, kind, on) for seq, kind, on in TOGGLES]
        b, _, _ = run(self.clip, SEED, shifted)
        self.assertNotEqual(a, b)

    def test_off_frames_match_no_fault_and_on_frames_match_always_on(self):
        # 켜고 끈 이력이 결함 위치를 바꾸지 않는다: 끈 동안은 그 결함이 없는 출력, 켠 동안은 늘 켠 출력과 같다
        script = [(200, "jitter", False), (200, "occlusion", False), (200, "dropout", False),
                  (500, "jitter", True), (500, "occlusion", True), (500, "dropout", True)]
        _, toggled, _ = run(self.clip, SEED, script)
        _, always, _ = run(self.clip, SEED)
        _, never, _ = run(self.clip, SEED, initially_on=())
        toggled, always, never = by_sequence(toggled), by_sequence(always), by_sequence(never)
        for seq in range(FRAMES):
            expected = always if seq < 200 or seq >= 500 else never
            self.assertEqual(seq in toggled, seq in expected, seq)
            if seq in toggled:
                self.assertEqual(toggled[seq].rotations, expected[seq].rotations, seq)
                self.assertEqual(toggled[seq].confidences, expected[seq].confidences, seq)
        # 세 결함 모두 실제로 들었다(검사가 헛돌지 않게)
        self.assertLess(len(always), FRAMES)
        self.assertTrue(any(0.0 in f.confidences for f in always.values()))
        self.assertTrue(any(always[s].rotations != never[s].rotations for s in always))

    def test_one_kind_off_leaves_other_kinds(self):
        # 다른 종류를 켜고 꺼도 가림 위치는 그대로다(끊김이 버린 프레임만 빠진다)
        _, alone, _ = run(self.clip, SEED, initially_on=("occlusion",))
        _, with_jitter, _ = run(self.clip, SEED, initially_on=("occlusion", "jitter"))
        _, all_on, _ = run(self.clip, SEED)
        self.assertEqual(len(alone), FRAMES)  # 끊김이 꺼져 있다
        occluded = {f.sequence for f in alone if 0.0 in f.confidences}
        self.assertTrue(occluded)
        self.assertEqual(occluded, {f.sequence for f in with_jitter if 0.0 in f.confidences})
        received = {f.sequence for f in all_on}
        self.assertEqual(occluded & received, {f.sequence for f in all_on if 0.0 in f.confidences})

    def test_control_lines_record_sequence(self):
        _, frames, log = run(self.clip, SEED, TOGGLES)
        controls = [(r["sequence"], r["kind"], r["enabled"]) for r in log if r["type"] == "control"]
        self.assertEqual(controls, TOGGLES)
        # 끈 동안에는 그 종류의 구간이 열리지 않는다
        for r in log:
            if r["type"] == "fault" and r["kind"] == "dropout":
                self.assertFalse(100 <= r["first_sequence"] < 420, r)
        received = {f.sequence for f in frames}
        self.assertTrue(all(seq in received for seq in range(100, 420)))


class SwitchTests(unittest.TestCase):
    def setUp(self):
        self.switch = sender_control.FaultSwitch(stages_for(bvh_reader.load(CLIP), SEED,
                                                            initially_on=("jitter",)))

    def test_status_and_set(self):
        self.assertEqual(self.switch.handle("vlfc1 status", 7),
                         "vlfc1 state dropout=0 occlusion=0 jitter=1 seq=7")
        self.assertEqual(self.switch.handle("vlfc1 set dropout 1\n", 8),
                         "vlfc1 state dropout=1 occlusion=0 jitter=1 seq=8")
        self.assertEqual(self.switch.handle("vlfc1 set jitter 0", 9),
                         "vlfc1 state dropout=1 occlusion=0 jitter=0 seq=9")

    def test_bad_commands_reply_error_without_change(self):
        before = self.switch.state()
        for text in ["", "hello", "vlfc1", "vlfc1 set dropout", "vlfc1 set dropout 2",
                     "vlfc1 set wind 1", "vlfc2 status", "vlfc1 set dropout 1 extra"]:
            self.assertTrue(self.switch.handle(text, 0).startswith("vlfc1 error"), text)
        self.assertEqual(self.switch.state(), before)

    def test_missing_kind_is_error(self):
        switch = sender_control.FaultSwitch([s for s in self.switch.stages["jitter"]])
        self.assertEqual(switch.handle("vlfc1 status", 0), "vlfc1 state jitter=1 seq=0")
        self.assertTrue(switch.handle("vlfc1 set dropout 1", 0).startswith("vlfc1 error"))

    def test_with_defaults_keeps_given_options(self):
        given = sender_faults.parse_occlusion("head:0.1:1")
        dropout, occlusions, jitters, on = sender_control.with_defaults(None, [given], [])
        self.assertEqual(on, {"occlusion"})
        self.assertEqual(occlusions, [given])
        self.assertEqual(dropout, sender_faults.parse_dropout(sender_control.DEFAULT_DROPOUT))
        self.assertEqual(jitters, [sender_faults.parse_jitter(sender_control.DEFAULT_JITTER)])


class ServerTests(unittest.TestCase):
    def test_udp_round_trip_without_blocking(self):
        switch = sender_control.FaultSwitch(stages_for(bvh_reader.load(CLIP), SEED, initially_on=()))
        server = sender_control.ControlServer(switch, 0)  # 빈 포트
        client = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        client.settimeout(2.0)
        try:
            self.assertEqual(server.poll(0), 0)  # 쌓인 명령이 없으면 바로 돌아온다
            client.sendto(b"vlfc1 set occlusion 1", server.address)
            client.sendto(b"vlfc1 status", server.address)
            handled = 0
            for _ in range(200):
                handled += server.poll(42)
                if handled == 2:
                    break
            self.assertEqual(handled, 2)
            self.assertEqual(client.recv(512), b"vlfc1 state dropout=0 occlusion=1 jitter=0 seq=42")
            self.assertEqual(client.recv(512), b"vlfc1 state dropout=0 occlusion=1 jitter=0 seq=42")
            self.assertTrue(switch.enabled("occlusion"))
        finally:
            client.close()
            server.close()

    def test_sender_polls_before_each_frame_and_skip_does_not(self):
        clip = bvh_reader.load(CLIP)
        stages = stages_for(clip, SEED)
        control = ScriptedControl(sender_control.FaultSwitch(stages), [])
        s, _, _ = collect([clip], stages=stages, control=control)
        s.skip(30)
        self.assertEqual(control.polled, [])
        s.run(max_frames=5)
        self.assertEqual(control.polled, [30, 31, 32, 33, 34])


class CliTests(unittest.TestCase):
    def main_with_control(self, *extra):
        with tempfile.TemporaryDirectory() as tmp, \
             mock.patch.object(sender_mod, "UdpTransport"), \
             mock.patch.object(sender_mod.Sender, "run") as run, \
             mock.patch("builtins.print"):
            path = os.path.join(tmp, "faults.jsonl")
            created = []
            original = sender_mod.Sender.__init__

            def spy(self, *args, **kwargs):
                original(self, *args, **kwargs)
                created.append(self)

            with mock.patch.object(sender_mod.Sender, "__init__", spy):
                sender_mod.main(["--clip", str(CLIP), "--control-port", str(free_port()), "--fault-log", path,
                                 *extra])
            with open(path, encoding="utf-8") as f:
                config = json.loads(f.readline())
        run.assert_called_once()
        return created[0], config

    def test_control_port_builds_all_kinds_with_given_ones_on(self):
        sender, config = self.main_with_control("--fault-jitter", "all:2")
        kinds = {s.kind: s.enabled for s in sender.stages}
        self.assertEqual(kinds, {"jitter": True, "occlusion": False, "dropout": False})
        self.assertEqual(config["control"]["enabled"], {"dropout": False, "occlusion": False, "jitter": True})
        self.assertEqual([f["kind"] for f in config["faults"]], ["jitter", "occlusion", "dropout"])
        self.assertEqual(config["faults"][0]["degrees"], 2.0)
        self.assertIsInstance(sender.control, sender_control.ControlServer)

    def test_without_control_port_nothing_changes(self):
        with mock.patch.object(sender_mod, "UdpTransport"), \
             mock.patch.object(sender_mod.Sender, "run"), \
             mock.patch("builtins.print"):
            created = []
            original = sender_mod.Sender.__init__

            def spy(self, *args, **kwargs):
                original(self, *args, **kwargs)
                created.append(self)

            with mock.patch.object(sender_mod.Sender, "__init__", spy):
                sender_mod.main(["--clip", str(CLIP)])
        self.assertIsNone(created[0].control)
        self.assertEqual([type(s).__name__ for s in created[0].stages], ["PassThrough"])

    def test_busy_control_port_exits(self):
        busy = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        busy.bind(("127.0.0.1", 0))
        try:
            with mock.patch.object(sender_mod, "UdpTransport"), \
                 mock.patch("sys.stderr"), mock.patch("builtins.print"):
                with self.assertRaises(SystemExit):
                    sender_mod.main(["--clip", str(CLIP), "--control-port", str(busy.getsockname()[1])])
                with self.assertRaises(SystemExit):
                    sender_mod.main(["--clip", str(CLIP), "--control-port", "70000"])
        finally:
            busy.close()


def free_port():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


if __name__ == "__main__":
    unittest.main()
