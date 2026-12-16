import socket
import time
import unittest
from unittest import mock

import bvh_reader
import bvh_udp_sender as sender_mod
import joint_stream

TINY = """HIERARCHY
ROOT Root
{{
  OFFSET 0 0 0
  CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation
  JOINT Child{suffix}
  {{
    OFFSET 0 {length} 0
    CHANNELS 3 Zrotation Xrotation Yrotation
    End Site
    {{
      OFFSET 0 1 0
    }}
  }}
}}
MOTION
Frames: {frames}
Frame Time: {frame_time}
{rows}
"""


def tiny_clip(frames=3, frame_time=0.1, suffix="", length=10):
    rows = "\n".join(f"{i} 0 0 0 0 0 0 0 {i}" for i in range(frames))
    text = TINY.format(suffix=suffix, length=length, frames=frames, frame_time=frame_time, rows=rows)
    return bvh_reader.parse(text, f"tiny{suffix}")


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


def collect(clips, **kwargs):
    packets = []
    playlist = sender_mod.Playlist([sender_mod.ClipStream(c, "test") for c in clips])
    clock = FakeClock()
    s = sender_mod.Sender(
        playlist,
        packets.append,
        clock=clock,
        sleep=clock.sleep,
        t0_clock=lambda: int(clock.now * 1e6),
        spin=0.0,
        **kwargs,
    )
    return s, packets, clock


def frames_of(packets):
    return [p for p in map(joint_stream.decode, packets) if isinstance(p, joint_stream.Frame)]


def skeletons_of(packets):
    return [p for p in map(joint_stream.decode, packets) if isinstance(p, joint_stream.Skeleton)]


class PacingTests(unittest.TestCase):
    def test_one_second_real_clock(self):
        # 실제 시계로 1초 동안 보낸 프레임 수가 30 fps에서 ±1 안이다
        clip = bvh_reader.load(sender_mod.DEFAULT_CLIPS[0])
        packets = []
        s = sender_mod.Sender(sender_mod.Playlist([sender_mod.ClipStream(clip, "t")]), packets.append)
        s.run(duration=1.0)
        expected = 1.0 / clip.frame_time
        self.assertLessEqual(abs(s.frames_sent - expected), 1.0, s.frames_sent)
        frames = frames_of(packets)
        span = (frames[-1].t0_micros - frames[0].t0_micros) / 1e6
        mean = span / (len(frames) - 1)
        self.assertAlmostEqual(mean, clip.frame_time, delta=0.002)

    def test_schedule_follows_frame_time_and_speed(self):
        s, packets, clock = collect([tiny_clip(frames=100, frame_time=0.04)], speed=2.0)
        s.run(duration=1.0)
        frames = frames_of(packets)
        self.assertEqual(len(frames), 50)  # 0.04 / 2 = 20 ms 간격
        for a, b in zip(frames, frames[1:]):
            self.assertAlmostEqual(b.t0_micros - a.t0_micros, 20_000, delta=1)

    def test_does_not_drift(self):
        s, packets, clock = collect([tiny_clip(frames=10, frame_time=1 / 30)])
        s.run(duration=60.0)
        self.assertEqual(s.frames_sent, 1800)

    def test_late_sender_resyncs_instead_of_bursting(self):
        s, packets, clock = collect([tiny_clip(frames=10, frame_time=0.1)])
        original = s.step

        def slow_step(now):
            if s.frames_sent == 3:
                clock.now += 1.0  # 한 번 1초 멈춘다
            return original(now)

        s.step = slow_step
        s.run(duration=3.0)
        t0 = [f.t0_micros for f in frames_of(packets)]
        gaps = [b - a for a, b in zip(t0, t0[1:])]
        # 멈춘 뒤 밀린 프레임은 하나만 바로 보내고, 그 뒤로는 다시 100 ms 간격이다.
        # 일정을 다시 잡지 않으면 밀린 10개를 한꺼번에 보낸다.
        self.assertLessEqual(sum(1 for g in gaps if g < 50_000), 1, gaps)
        stall = gaps.index(max(gaps))
        for g in gaps[stall + 2:]:
            self.assertAlmostEqual(g, 100_000, delta=1)


class PlaylistTests(unittest.TestCase):
    def test_loops_and_chains_clips(self):
        a = tiny_clip(frames=3, suffix="A")
        b = tiny_clip(frames=2, suffix="B", length=20)
        s, packets, clock = collect([a, b])
        s.run(max_frames=11)
        frames = frames_of(packets)
        ids = {sender_mod.ClipStream(a, "test").skeleton.skeleton_id: "A",
               sender_mod.ClipStream(b, "test").skeleton.skeleton_id: "B"}
        self.assertEqual(len(ids), 2)
        order = "".join(ids[f.skeleton_id] for f in frames)
        self.assertEqual(order, "AAABBAAABBA")
        # 루트 위치는 프레임 번호(Xposition)를 따라간다
        self.assertEqual([f.root_position[0] for f in frames], [0, 1, 2, 0, 1, 0, 1, 2, 0, 1, 0])
        self.assertEqual([f.sequence for f in frames], list(range(11)))

    def test_skeleton_sent_first_on_change_and_every_second(self):
        a = tiny_clip(frames=30, frame_time=0.1, suffix="A")
        b = tiny_clip(frames=30, frame_time=0.1, suffix="B")
        s, packets, clock = collect([a, b])
        s.run(duration=6.0)  # A 3초, B 3초
        decoded = [joint_stream.decode(p) for p in packets]
        self.assertIsInstance(decoded[0], joint_stream.Skeleton)
        skeletons = skeletons_of(packets)
        # 시작, 1, 2초, B로 바뀔 때, 4, 5초
        self.assertEqual(len(skeletons), 6)
        # 프레임 앞에는 늘 같은 뼈대 ID의 뼈대 패킷이 먼저 와 있다
        current = None
        for p in decoded:
            if isinstance(p, joint_stream.Skeleton):
                current = p.skeleton_id
            else:
                self.assertEqual(p.skeleton_id, current)

    def test_skeleton_matches_bvh(self):
        clip = bvh_reader.load(sender_mod.DEFAULT_CLIPS[0])
        s, packets, clock = collect([clip])
        s.run(max_frames=1)
        skeleton = skeletons_of(packets)[0]
        self.assertEqual([(j.name, j.parent) for j in skeleton.joints],
                         [(j.name, j.parent) for j in clip.joints])
        frame = frames_of(packets)[0]
        self.assertEqual(len(frame.rotations), 22)
        self.assertEqual(frame.confidences, [1.0] * 22)
        expected = bvh_reader.euler_to_quat(["Zrotation", "Xrotation", "Yrotation"], clip.frames[0][9:12])
        for got, want in zip(frame.rotations[1], expected):
            self.assertAlmostEqual(got, want, places=6)
        for got, want in zip(frame.root_position, clip.frames[0][6:9]):
            self.assertAlmostEqual(got, want, places=3)


class StageTests(unittest.TestCase):
    def test_stage_can_drop_and_duplicate(self):
        def drop_odd(frame):
            return [] if frame.sequence % 2 else [frame]

        def duplicate(frame):
            return [frame, frame]

        s, packets, clock = collect([tiny_clip(frames=10)], stages=[drop_odd, duplicate])
        s.run(max_frames=6)
        self.assertEqual([f.sequence for f in frames_of(packets)], [0, 0, 2, 2, 4, 4])


class CliTests(unittest.TestCase):
    def test_arguments_reach_sender(self):
        clip = sender_mod.DEFAULT_CLIPS[0]
        with mock.patch.object(sender_mod, "UdpTransport") as transport, \
             mock.patch.object(sender_mod.Sender, "run") as run, \
             mock.patch("builtins.print"):
            sender_mod.main(["--host", "10.0.0.2", "--port", "40000", "--clip", str(clip),
                             "--clip", str(clip), "--speed", "0.5", "--duration", "2"])
        transport.assert_called_once_with("10.0.0.2", 40000)
        run.assert_called_once_with(duration=2.0)

    def test_rejects_non_positive_speed(self):
        with self.assertRaises(SystemExit):
            sender_mod.main(["--speed", "0"])


class UdpTests(unittest.TestCase):
    def test_packets_arrive_over_loopback(self):
        receiver = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        receiver.bind(("127.0.0.1", 0))
        receiver.settimeout(2.0)
        port = receiver.getsockname()[1]
        try:
            playlist = sender_mod.Playlist([sender_mod.ClipStream(tiny_clip(), "udp")])
            transport = sender_mod.UdpTransport("127.0.0.1", port)
            s = sender_mod.Sender(playlist, transport)
            s.run(max_frames=3)
            transport.close()
            got = [joint_stream.decode(receiver.recvfrom(65535)[0]) for _ in range(4)]
        finally:
            receiver.close()
        self.assertIsInstance(got[0], joint_stream.Skeleton)
        self.assertEqual([f.sequence for f in got[1:]], [0, 1, 2])
        now = time.time_ns() // 1000
        self.assertLess(abs(now - got[-1].t0_micros), 5_000_000)


if __name__ == "__main__":
    unittest.main()
