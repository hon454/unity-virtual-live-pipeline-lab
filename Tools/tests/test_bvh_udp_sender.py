import math
import socket
import time
import unittest
from unittest import mock

import bvh_reader
import bvh_udp_sender as sender_mod
import joint_stream
import sender_faults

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
        # 루트 위치는 프레임 번호(Xposition)를 따라가고, 경계에서 잇지 않는다(#205)
        xs = [f.root_position[0] for f in frames]
        self.assertEqual(xs[:3], [0, 1, 2])
        self.assertAlmostEqual(xs[3], 0, places=5)  # B의 첫 프레임은 B 자기 자리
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


def tiny_walk(frames, step=1.0, frame_time=0.1, suffix=""):
    """x로 프레임마다 step씩 걷고 높이(Y)가 프레임마다 바뀌는 클립."""
    rows = "\n".join(f"{i * step} {90 + i % 3} {-i * step} 0 0 0 0 0 0" for i in range(frames))
    text = TINY.format(suffix=suffix, length=10, frames=frames, frame_time=frame_time, rows=rows)
    return bvh_reader.parse(text, f"walk{suffix}")


def horizontal_step(a, b):
    return math.hypot(b[0] - a[0], b[2] - a[2])


def roots(playlist, count):
    out = []
    for _ in range(count):
        out.append(playlist.pose()[0])
        playlist.advance()
    return out


class RootSnapTests(unittest.TestCase):
    """기본(#205): 경계에서 루트 수평 위치를 잇지 않는다. 새 클립 첫 프레임은 그 클립 자기 자리다."""

    def test_first_frame_after_lap_is_clip_first_root(self):
        clip = tiny_walk(frames=100)
        stream = sender_mod.ClipStream(clip, "t")
        path = roots(sender_mod.Playlist([stream]), 300)
        for boundary in (100, 200):
            self.assertEqual(path[boundary], stream.pose(0)[0], boundary)
        self.assertEqual(path[:100], [stream.pose(i)[0] for i in range(100)])

    def test_chained_clips_start_at_their_own_root(self):
        a = tiny_walk(frames=50, suffix="A")
        b = tiny_walk(frames=40, step=-2.0, suffix="B")
        sa, sb = sender_mod.ClipStream(a, "t"), sender_mod.ClipStream(b, "t")
        playlist = sender_mod.Playlist([sa, sb])
        self.assertEqual(playlist.root_offset(), (0.0, 0.0))
        path = roots(playlist, 200)
        for boundary, stream in ((50, sb), (90, sa), (140, sb), (180, sa)):
            self.assertEqual(path[boundary], stream.pose(0)[0], boundary)

    def test_default_clips_first_frame_after_boundary_is_clip_first_root(self):
        # 기본 두 클립을 두 바퀴 돌린다. 경계(짧은 → 긴, 긴 → 짧은) 다음 첫 프레임의 루트 수평 위치는 새 클립 첫
        # 프레임 그대로다. 몸 방향 잇기(#68)는 새 클립 첫 루트를 중심으로 경로를 돌리므로 첫 프레임을 옮기지 않고,
        # 자세 잇기(#75)는 루트 위치를 건드리지 않는다.
        streams = [sender_mod.ClipStream(bvh_reader.load(p), "t") for p in sender_mod.DEFAULT_CLIPS]
        total = sum(s.frame_count for s in streams)
        first = streams[0].frame_count
        path = roots(sender_mod.Playlist(streams), 2 * total + 1)
        boundaries = ((first, streams[1]), (total, streams[0]), (total + first, streams[1]), (2 * total, streams[0]))
        jumps = []
        for index, stream in boundaries:
            want = stream.pose(0)[0]
            for got, w in zip(path[index], want):
                self.assertAlmostEqual(got, w, places=6)
            jumps.append(horizontal_step(path[index - 1], path[index]))
        # 긴 클립 끝 → 짧은 클립 처음은 2.7 m 뛴다(무대가 이 점프에서 컷한다). 짧은 → 긴 쪽은 0.2 m 남짓이다
        self.assertGreater(jumps[1], 250.0, jumps)
        self.assertLess(jumps[0], 25.0, jumps)

    def test_yaw_and_pose_blend_still_run(self):
        # 위치만 잇지 않는다. 방향(#68)과 자세(#75) 잇기는 그대로 돈다
        clip = tiny_dance(frames=100)
        playlist = sender_mod.Playlist([sender_mod.ClipStream(clip, "t")])
        for _ in range(100):
            playlist.pose()
            playlist.advance()
        self.assertNotEqual(playlist.yaw_offset(), 0.0)
        self.assertGreater(playlist.pose_weight(), 0.0)
        self.assertEqual(playlist.root_offset(), (0.0, 0.0))


class RootContinuityTests(unittest.TestCase):
    """--root-blend(#205 전 기본, #63): 경계에서 루트 수평 위치를 잇고 천천히 클립 자리로 되돌린다."""

    def test_lap_boundary_continues_from_previous_frame(self):
        clip = tiny_walk(frames=100)  # 10초, 한 프레임 1 이동, 끝과 처음 차이 99
        playlist = sender_mod.Playlist([sender_mod.ClipStream(clip, "t")], root_blend=True)
        path = roots(playlist, 300)
        steps = [horizontal_step(a, b) for a, b in zip(path, path[1:])]
        # 경계에서 한 프레임 이동량(1) 수준을 넘지 않는다. 이어 붙이지 않으면 경계에서 99·√2 튄다
        self.assertLessEqual(steps[99], 1.0 + 1e-6)
        self.assertLessEqual(steps[199], 1.0 + 1e-6)
        # 되돌아가는 동안에도 순간 이동은 없다
        self.assertLess(max(steps), 5.0, max(steps))

    def test_height_keeps_clip_value(self):
        clip = tiny_walk(frames=100)
        playlist = sender_mod.Playlist([sender_mod.ClipStream(clip, "t")])
        path = roots(playlist, 250)
        for i, root in enumerate(path):
            self.assertAlmostEqual(root[1], clip.frames[i % 100][1], places=5)

    def test_returns_to_clip_position_after_blend(self):
        clip = tiny_walk(frames=100)
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream], blend_speed=60.0, blend_min=1.0, root_blend=True)
        path = roots(playlist, 200)
        # 거리 99·√2 ≈ 140 → 1.5 × 140 / 60 ≈ 3.5초 = 35프레임 뒤에는 클립 위치 그대로다
        for i in range(140, 200):
            want = stream.pose(i - 100)[0]
            for got, w in zip(path[i], want):
                self.assertAlmostEqual(got, w, places=5)

    def test_chained_clips_follow_same_rule(self):
        a = tiny_walk(frames=50, suffix="A")
        b = tiny_walk(frames=40, step=-2.0, suffix="B")
        playlist = sender_mod.Playlist([sender_mod.ClipStream(a, "t"), sender_mod.ClipStream(b, "t")],
                                      root_blend=True)
        path = roots(playlist, 200)
        steps = [horizontal_step(x, y) for x, y in zip(path, path[1:])]
        for boundary in (49, 89, 139, 179):  # A→B, B→A, A→B, B→A
            self.assertLessEqual(steps[boundary], 2.0 * math.sqrt(2) + 1e-6, boundary)

    def test_stays_on_stage_over_many_laps(self):
        # 보간이 클립보다 길어도 오프셋이 바퀴마다 쌓이지 않는다
        clip = tiny_walk(frames=5)
        playlist = sender_mod.Playlist([sender_mod.ClipStream(clip, "t")], blend_speed=1.0, root_blend=True)
        path = roots(playlist, 500)
        self.assertLess(max(math.hypot(r[0], r[2]) for r in path), 10.0)

    def test_static_clip_is_not_offset(self):
        moving = tiny_walk(frames=10, suffix="A")
        rows = "\n".join("0 0 0 0 0 0 0 0 0" for _ in range(10))  # 위치 채널이 늘 0
        static = bvh_reader.parse(TINY.format(suffix="B", length=10, frames=10, frame_time=0.1, rows=rows))
        playlist = sender_mod.Playlist([sender_mod.ClipStream(moving, "t"),
                                        sender_mod.ClipStream(static, "t")], root_blend=True)
        path = roots(playlist, 20)
        self.assertEqual([r[0] for r in path[10:]], [0.0] * 10)

    def test_default_clips_have_no_jump(self):
        # 기본 두 클립을 두 바퀴 돌린다. 짧은 클립 끝 → 긴 클립 처음(약 0.2 m),
        # 긴 클립 끝 → 짧은 클립 처음(약 2.7 m)의 차이가 프레임 사이 이동으로 나타나지 않는다.
        streams = [sender_mod.ClipStream(bvh_reader.load(p), "t") for p in sender_mod.DEFAULT_CLIPS]
        total = sum(s.frame_count for s in streams)
        clip_max = 0.0
        for stream in streams:
            clip_path = [stream.pose(i)[0] for i in range(stream.frame_count)]
            clip_max = max(clip_max, max(horizontal_step(a, b) for a, b in zip(clip_path, clip_path[1:])))
        path = roots(sender_mod.Playlist(streams, root_blend=True), 2 * total + 1)
        steps = [horizontal_step(a, b) for a, b in zip(path, path[1:])]
        first = streams[0].frame_count
        for boundary in (first - 1, total - 1, total + first - 1, 2 * total - 1):
            self.assertLess(steps[boundary], 1.0, boundary)  # 1 cm 미만
        # 경계 뒤 보간 중에도 클립 안에서 가장 빠른 한 프레임 이동을 넘지 않는다
        self.assertLessEqual(max(steps), clip_max + 1e-3)


def tiny_turn(frames, turn=1.0, tilt=10.0, step=1.0, frame_time=0.1, suffix=""):
    """프레임마다 turn도씩 왼쪽으로 돌며 몸 앞(로컬 +x)으로 step씩 걷는 클립. X축으로 tilt도 기울어 있다.

    회전 채널은 Zrotation Xrotation Yrotation이라 R = Rx(tilt) · Ry(yaw)다. 마지막과 첫 프레임의
    방향 차이는 (frames - 1) × turn이다.
    """
    rows, x, z = [], 0.0, 0.0
    for i in range(frames):
        yaw = i * turn
        rows.append(f"{x} 90 {z} 0 {tilt} {yaw} 0 0 0")
        x += step * math.cos(math.radians(yaw + turn))
        z -= step * math.sin(math.radians(yaw + turn))
    text = TINY.format(suffix=suffix, length=10, frames=frames, frame_time=frame_time,
                       rows="\n".join(rows))
    return bvh_reader.parse(text, f"turn{suffix}")


def facings(playlist, count):
    """(루트 위치, Hips 세계 회전)을 count 프레임 모은다."""
    out = []
    for _ in range(count):
        root, rotations = playlist.pose()
        out.append((root, playlist.current.root_rotation(rotations)))
        playlist.advance()
    return out


def yaw_step(a, b):
    """회전 a에서 b로 갈 때 수평으로 돈 각(도, 절댓값)."""
    return abs(sender_mod.yaw_degrees(bvh_reader.quat_mul(b, sender_mod._inverse(a))))


def tilt_of(q):
    up = bvh_reader.quat_rotate(q, (0.0, 1.0, 0.0))
    return math.degrees(math.acos(max(-1.0, min(1.0, up[1]))))


def heading_of(v):
    return math.degrees(math.atan2(-v[2], v[0]))


class FacingContinuityTests(unittest.TestCase):
    def test_lap_boundary_yaw_is_one_frame_turn(self):
        clip = tiny_turn(frames=100)  # 끝과 처음 방향 차이 99도
        playlist = sender_mod.Playlist([sender_mod.ClipStream(clip, "t")])
        path = facings(playlist, 300)
        steps = [yaw_step(a[1], b[1]) for a, b in zip(path, path[1:])]
        # 클립 안에서는 프레임마다 1도 돈다. 이어 붙이지 않으면 경계에서 99도 돈다
        self.assertLessEqual(steps[99], 1.0 + 1e-6)
        self.assertLessEqual(steps[199], 1.0 + 1e-6)

    def test_tilt_keeps_clip_value(self):
        # 방향 잇기만 보면 기울기는 클립 값 그대로다. 자세 잇기(#75)를 켜면 경계 뒤 잠깐 Hips 기울기도 섞인다
        clip = tiny_turn(frames=100)
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream], pose_blend=False)
        path = facings(playlist, 250)
        for i, (_, rotation) in enumerate(path):
            want = stream.root_rotation(stream.pose(i % 100)[1])
            self.assertAlmostEqual(tilt_of(rotation), tilt_of(want), places=6)
            self.assertAlmostEqual(tilt_of(rotation), 10.0, places=6)

    def test_tilt_returns_to_clip_value_after_pose_blend(self):
        clip = tiny_turn(frames=100)
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream])
        path, weights = [], []
        for _ in range(250):
            weights.append(playlist.pose_weight())
            root, rotations = playlist.pose()
            path.append(stream.root_rotation(rotations))
            playlist.advance()
        self.assertGreater(weights[100], 0.0)
        for i, rotation in enumerate(path):
            if weights[i] == 0.0:
                self.assertAlmostEqual(tilt_of(rotation), 10.0, places=6)

    def test_yaw_offset_returns_within_speed_limit(self):
        clip = tiny_turn(frames=100)
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream], yaw_speed=30.0, yaw_min=1.0)
        offsets = []
        for _ in range(250):
            offsets.append(playlist.yaw_offset())
            playlist.pose()
            playlist.advance()
        self.assertAlmostEqual(abs(offsets[100]), 99.0, delta=1.5)  # 기울기 때문에 twist가 조금 다르다
        blend = offsets[100:200]  # 경계 프레임(100)부터 다음 경계 전까지
        rates = [abs(b - a) / clip.frame_time for a, b in zip(blend, blend[1:])]
        self.assertLessEqual(max(rates), 30.0 + 1e-6)
        # 99도 → 1.5 × 99 / 30 ≈ 5초 = 50프레임 뒤에는 0이고, 그 뒤로는 클립 방향 그대로다
        self.assertEqual(offsets[150:200], [0.0] * 50)
        path = facings(sender_mod.Playlist([stream]), 200)
        for i in range(150, 200):
            want = stream.root_rotation(stream.pose(i - 100)[1])
            self.assertLess(yaw_step(path[i][1], want), 1e-6)

    def test_root_path_turns_with_body(self):
        # 클립은 몸 앞으로 걷는다. 경계 뒤 yaw를 되돌리는 동안에도 걷는 방향이 몸 방향을 따라야 한다.
        # 위치 오프셋이 줄며 생기는 이동은 #63의 몫이라 빼고 본다
        clip = tiny_turn(frames=100)
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream])
        path = []
        for _ in range(160):
            dx, dz = playlist.root_offset()
            root, rotations = playlist.pose()
            path.append(((root[0] - dx, root[1], root[2] - dz), stream.root_rotation(rotations),
                         playlist.yaw_offset()))
            playlist.advance()
        self.assertGreater(abs(path[100][2]), 90.0)
        pivot = stream.pose(0)[0]
        for i in range(100, 160):
            # 루트 = 새 클립 첫 루트 + yaw만큼 돌린 클립 이동 (+ 위치 오프셋)
            clip_root = stream.pose(i - 100)[0]
            turn = bvh_reader.quat_axis_angle((0.0, 1.0, 0.0), path[i][2])
            d = bvh_reader.quat_rotate(turn, (clip_root[0] - pivot[0], 0.0, clip_root[2] - pivot[2]))
            for got, want in zip(path[i][0], (pivot[0] + d[0], clip_root[1], pivot[2] + d[2])):
                self.assertAlmostEqual(got, want, places=6)
        # 되돌림 초반(각속도가 아직 작을 때) 걷는 방향이 몸 방향을 따른다. 경로를 돌리지 않으면 99도 어긋난다
        for i in range(100, 105):
            (a, rotation, _), (b, _, _) = path[i], path[i + 1]
            travel = heading_of((b[0] - a[0], 0.0, b[2] - a[2]))
            facing = heading_of(bvh_reader.quat_rotate(rotation, (1.0, 0.0, 0.0)))
            self.assertLess(abs((travel - facing + 180.0) % 360.0 - 180.0), 5.0, i)

    def test_chained_clips_follow_same_rule(self):
        a = tiny_turn(frames=50, turn=2.0, suffix="A")
        b = tiny_turn(frames=40, turn=-3.0, tilt=0.0, suffix="B")
        playlist = sender_mod.Playlist([sender_mod.ClipStream(a, "t"), sender_mod.ClipStream(b, "t")])
        path = facings(playlist, 200)
        steps = [yaw_step(x[1], y[1]) for x, y in zip(path, path[1:])]
        for boundary in (49, 89, 139, 179):
            self.assertLessEqual(steps[boundary], 3.0 + 1e-6, boundary)

    def test_default_clips_have_no_turn_jump(self):
        streams = [sender_mod.ClipStream(bvh_reader.load(p), "t") for p in sender_mod.DEFAULT_CLIPS]
        total = sum(s.frame_count for s in streams)
        clip_max = 0.0
        for stream in streams:
            rots = [stream.root_rotation(stream.pose(i)[1]) for i in range(stream.frame_count)]
            clip_max = max(clip_max, max(yaw_step(a, b) for a, b in zip(rots, rots[1:])))
        path = facings(sender_mod.Playlist(streams), 2 * total + 1)
        steps = [yaw_step(a[1], b[1]) for a, b in zip(path, path[1:])]
        first = streams[0].frame_count
        for boundary in (first - 1, total - 1, total + first - 1, 2 * total - 1):
            # 이어 붙이지 않으면 15~22도 돈다. 클립 안 한 프레임 회전의 중앙값(1~2도) 수준이다
            self.assertLess(steps[boundary], 3.0, (boundary, steps[boundary]))
        # 되돌리는 동안에도 클립 안에서 가장 빠른 한 프레임 회전을 넘지 않는다
        self.assertLessEqual(max(steps), clip_max + 1.0)

    def test_short_clip_alone(self):
        stream = sender_mod.ClipStream(bvh_reader.load(sender_mod.DEFAULT_CLIPS[0]), "t")
        n = stream.frame_count
        path = facings(sender_mod.Playlist([stream]), 2 * n + 1)
        blended = facings(sender_mod.Playlist([stream], root_blend=True), 2 * n + 1)
        for boundary in (n - 1, 2 * n - 1):
            self.assertLess(yaw_step(path[boundary][1], path[boundary + 1][1]), 3.0)
            # 기본은 클립 첫 자리로 1.7 m 뛰고(#205), --root-blend면 잇는다
            self.assertEqual(path[boundary + 1][0], stream.pose(0)[0])
            self.assertLess(horizontal_step(blended[boundary][0], blended[boundary + 1][0]), 1.0)


def tiny_dance(frames, arm=1.0, turn=1.0, tilt=10.0, frame_time=0.1, suffix=""):
    """tiny_turn처럼 돌며 Child(팔)를 프레임마다 arm도씩 Y축으로 돌리는 클립.

    마지막과 첫 프레임의 팔 차이는 (frames - 1) × arm도다.
    """
    rows = []
    for i in range(frames):
        rows.append(f"0 90 0 0 {tilt} {i * turn} 0 0 {i * arm}")
    text = TINY.format(suffix=suffix, length=10, frames=frames, frame_time=frame_time,
                       rows="\n".join(rows))
    return bvh_reader.parse(text, f"dance{suffix}")


def joint_step(a, b):
    """두 자세(관절별 로컬 회전) 사이에서 가장 많이 돈 관절의 회전각(도)."""
    return max(sender_mod.angle_degrees(bvh_reader.quat_mul(y, sender_mod._inverse(x)))
               for x, y in zip(a, b))


def poses(playlist, count):
    """(루트 위치, 관절별 로컬 회전, Hips 세계 회전, 그 프레임의 yaw 오프셋, 자세 비율)을 모은다."""
    out = []
    for _ in range(count):
        yaw, weight = playlist.yaw_offset(), playlist.pose_weight()
        root, rotations = playlist.pose()
        out.append((root, rotations, playlist.current.root_rotation(rotations), yaw, weight))
        playlist.advance()
    return out


class PoseContinuityTests(unittest.TestCase):
    """경계에서 관절 회전을 섞는다(#75). 위치(#63)와 방향(#68) 잇기 위에 얹힌다."""

    def test_lap_boundary_pose_step_is_one_frame_motion(self):
        clip = tiny_dance(frames=100, arm=1.0, turn=0.0)  # 팔이 끝과 처음에 99도 다르다
        stream = sender_mod.ClipStream(clip, "t")
        path = poses(sender_mod.Playlist([stream], pose_speed=180.0), 300)
        steps = [joint_step(a[1], b[1]) for a, b in zip(path, path[1:])]
        # 이어 붙이지 않으면 경계에서 99도 튄다
        off = poses(sender_mod.Playlist([stream], pose_blend=False), 101)
        self.assertGreater(joint_step(off[99][1], off[100][1]), 98.0)
        # 경계 프레임은 직전 자세 그대로다. 한 프레임 동작(1도)을 넘지 않는다
        self.assertLessEqual(steps[99], 1.0 + 1e-6)
        self.assertLessEqual(steps[199], 1.0 + 1e-6)
        # 되돌리는 동안 더해지는 회전은 각속도 상한(180 °/s × 0.1초 = 18도)을 넘지 않는다
        self.assertLessEqual(max(steps), 1.0 + 18.0 + 1e-6)

    def test_returns_to_clip_pose_after_blend(self):
        clip = tiny_dance(frames=100, arm=1.0, turn=0.0)
        stream = sender_mod.ClipStream(clip, "t")
        path = poses(sender_mod.Playlist([stream], pose_speed=180.0, pose_min=0.5), 200)
        # 99도 → 1.5 × 99 / 180 ≈ 0.83초 → 올림 9프레임
        self.assertEqual([p[4] > 0.0 for p in path[100:111]], [True] * 9 + [False] * 2)
        for i in range(109, 200):
            want = stream.pose(i - 100)[1]
            self.assertLess(joint_step(path[i][1], want), 1e-4, i)

    def test_hips_yaw_and_root_path_match_facing_continuity(self):
        # 자세를 섞는 동안에도 Hips yaw와 루트 경로는 방향 잇기(#68) 결과 그대로다
        clip = tiny_dance(frames=100, arm=2.0, turn=1.0, tilt=10.0)
        stream = sender_mod.ClipStream(clip, "t")
        on = poses(sender_mod.Playlist([stream]), 300)
        off = poses(sender_mod.Playlist([stream], pose_blend=False), 300)
        self.assertTrue(any(p[4] > 0.0 for p in on))
        for i, (a, b) in enumerate(zip(on, off)):
            self.assertEqual(a[0], b[0])  # 루트 경로
            self.assertEqual(a[3], b[3])  # yaw 오프셋
            self.assertLess(yaw_step(a[2], b[2]), 1e-6, i)  # Hips 수평 방향
            clip_hips = stream.root_rotation(stream.pose(i % 100)[1])
            relative = sender_mod.yaw_degrees(bvh_reader.quat_mul(a[2], sender_mod._inverse(clip_hips)))
            self.assertAlmostEqual(sender_mod._wrap(relative - a[3]), 0.0, places=6)
        # Hips 세계 회전(기울기 포함)도 경계에서 한 프레임 회전(1도) 수준이다
        for boundary in (99, 199):
            self.assertLessEqual(sender_mod.angle_degrees(bvh_reader.quat_mul(
                on[boundary + 1][2], sender_mod._inverse(on[boundary][2]))), 1.0 + 1e-6)

    def test_chained_clips_match_joints_by_name(self):
        a = tiny_dance(frames=50, arm=2.0, suffix="")
        b = tiny_dance(frames=40, arm=-3.0, suffix="")
        c = tiny_dance(frames=30, arm=1.0, suffix="X")  # 팔 이름이 달라 팔은 섞지 않는다
        playlist = sender_mod.Playlist([sender_mod.ClipStream(x, "t") for x in (a, b, c)])
        path = poses(playlist, 200)
        steps = [joint_step(x[1], y[1]) for x, y in zip(path, path[1:])]
        for boundary in (49, 169):  # A→B, C→A
            self.assertLessEqual(steps[boundary], 3.0 + 1e-6, boundary)
        # B→C: 이름이 같은 Root만 잇고, 이름이 다른 팔은 클립 값 그대로 시작한다
        root_step = sender_mod.angle_degrees(bvh_reader.quat_mul(path[90][1][0],
                                                                 sender_mod._inverse(path[89][1][0])))
        self.assertLessEqual(root_step, 3.0 + 1e-6)
        self.assertEqual(path[90][1][1], sender_mod.ClipStream(c, "t").pose(0)[1][1])

    def test_default_clips_have_no_pose_jump(self):
        streams = [sender_mod.ClipStream(bvh_reader.load(p), "t") for p in sender_mod.DEFAULT_CLIPS]
        total = sum(s.frame_count for s in streams)
        within = []
        for stream in streams:
            rots = [stream.pose(i)[1] for i in range(stream.frame_count)]
            within += [joint_step(a, b) for a, b in zip(rots, rots[1:])]
        within.sort()
        median, clip_max = within[len(within) // 2], within[-1]
        first = streams[0].frame_count
        boundaries = (first - 1, total - 1, total + first - 1, 2 * total - 1)
        off = poses(sender_mod.Playlist(streams, pose_blend=False), 2 * total + 1)
        for boundary in boundaries:
            # 이어 붙이지 않으면 관절 하나가 110~126도 튄다
            self.assertGreater(joint_step(off[boundary][1], off[boundary + 1][1]), 100.0)
        path = poses(sender_mod.Playlist(streams), 2 * total + 1)
        steps = [joint_step(a[1], b[1]) for a, b in zip(path, path[1:])]
        for boundary in boundaries:
            # 경계 프레임의 관절 회전 변화는 클립 안 한 프레임 동작의 중앙값(7~13도)보다 작다
            self.assertLess(steps[boundary], median, (boundary, steps[boundary]))
            # 되돌리는 동안에도 클립 안에서 가장 큰 한 프레임 동작을 넘지 않는다
            window = steps[boundary:boundary + 45]
            self.assertLessEqual(max(window), clip_max, (boundary, max(window)))


def hips_of(frame, stream):
    return stream.root_rotation(list(frame.rotations))


class FacingWithFaultsTests(unittest.TestCase):
    """결함 단계는 Playlist 뒤에 있어 이어 붙이기를 흐트리지 않는다."""

    def run_sender(self, clip, stages_for):
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream])
        skeletons = {stream.skeleton.skeleton_id: [j.name for j in clip.joints]}
        packets = []
        clock = FakeClock()
        s = sender_mod.Sender(playlist, packets.append, clock=clock, sleep=clock.sleep,
                              t0_clock=lambda: int(clock.now * 1e6), spin=0.0,
                              stages=stages_for(clip.frame_time, skeletons))
        s.run(max_frames=300)
        return stream, {f.sequence: f for f in frames_of(packets)}

    def test_dropout_and_occlusion_keep_boundary_continuous(self):
        clip = tiny_turn(frames=100)
        stream, clean = self.run_sender(clip, lambda dt, sk: None)
        _, faulty = self.run_sender(clip, lambda dt, sk: sender_faults.build_stages(
            (0.3, 0.5), [("child", ("Child",), 0.5, 1.0)], 7, dt, sk))
        self.assertLess(len(faulty), len(clean))  # 끊김이 실제로 들었다
        self.assertTrue(any(0.0 in f.confidences for f in faulty.values()))  # 가림도 들었다
        for seq, frame in faulty.items():
            want = clean[seq]
            for got, w in zip(frame.root_position, want.root_position):
                self.assertAlmostEqual(got, w, places=4)
            self.assertLess(yaw_step(hips_of(frame, stream), hips_of(want, stream)), 1e-3)
        # 결함이 없을 때 경계는 한 프레임 회전량 수준이다
        self.assertLessEqual(yaw_step(hips_of(clean[99], stream), hips_of(clean[100], stream)), 1.0 + 1e-3)

    def test_jitter_does_not_feed_back_into_blend(self):
        clip = tiny_turn(frames=100)
        stream, clean = self.run_sender(clip, lambda dt, sk: None)
        _, jittered = self.run_sender(clip, lambda dt, sk: sender_faults.build_stages(
            None, [], 7, dt, sk, jitters=[("all", ("all",), 3.0, None, None)]))
        self.assertEqual(sorted(jittered), sorted(clean))
        diffs = []
        for seq, frame in jittered.items():
            self.assertEqual(frame.root_position, clean[seq].root_position)
            diffs.append(yaw_step(hips_of(frame, stream), hips_of(clean[seq], stream)))
        # 떨림은 프레임마다 따로 든다. 경계 뒤로 갈수록 쌓이지 않는다
        self.assertGreater(max(diffs), 0.1)
        self.assertLess(max(diffs[150:]), 15.0)
        self.assertLess(sum(diffs[150:]) / len(diffs[150:]), sum(diffs) / len(diffs) * 1.5)


class PoseWithFaultsTests(unittest.TestCase):
    """자세 잇기는 결함 단계 앞에서 끝나서, 결함 구간과 로그를 바꾸지 않는다."""

    def run_sender(self, clip, pose_blend=True):
        stream = sender_mod.ClipStream(clip, "t")
        playlist = sender_mod.Playlist([stream], pose_blend=pose_blend)
        skeletons = {stream.skeleton.skeleton_id: [j.name for j in clip.joints]}
        lines, packets = [], []
        clock = FakeClock()
        log = sender_faults.FaultLog(lines.append, lambda: int(clock.now * 1e6))
        stages = sender_faults.build_stages(
            (0.2, 0.5), [("child", ("Child",), 0.3, 1.0)], 11, clip.frame_time, skeletons, log=log,
            jitters=[("all", ("all",), 2.0, 0.3, 1.0)])
        log.config(11, stages)
        s = sender_mod.Sender(playlist, packets.append, clock=clock, sleep=clock.sleep,
                              t0_clock=lambda: int(clock.now * 1e6), spin=0.0, stages=stages)
        s.run(max_frames=300)
        log.close()
        return packets, lines

    def test_same_seed_same_result_and_same_fault_log(self):
        clip = tiny_dance(frames=100, arm=1.0)
        packets, lines = self.run_sender(clip)
        again, again_lines = self.run_sender(clip)
        self.assertEqual(packets, again)
        self.assertEqual(lines, again_lines)
        # 자세 잇기를 꺼도 결함 구간, 로그, 빠진 시퀀스는 같다. 바뀌는 것은 관절 회전뿐이다
        off, off_lines = self.run_sender(clip, pose_blend=False)
        self.assertEqual(lines, off_lines)
        self.assertGreater(len(lines), 3)
        on_frames, off_frames = frames_of(packets), frames_of(off)
        self.assertEqual([f.sequence for f in on_frames], [f.sequence for f in off_frames])
        self.assertEqual([f.confidences for f in on_frames], [f.confidences for f in off_frames])
        self.assertEqual([f.root_position for f in on_frames], [f.root_position for f in off_frames])
        self.assertNotEqual([f.rotations for f in on_frames], [f.rotations for f in off_frames])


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
        run.assert_called_once_with(duration=2.0, max_frames=None)

    def test_root_blend_option_reaches_playlist(self):
        clip = sender_mod.DEFAULT_CLIPS[0]
        seen = []
        real = sender_mod.build_playlist

        def spy(paths, source_id, root_blend=False):
            playlist = real(paths, source_id, root_blend=root_blend)
            seen.append(playlist.root_blend)
            return playlist

        for argv, want in (([], False), (["--root-blend"], True)):
            with mock.patch.object(sender_mod, "UdpTransport"), \
                 mock.patch.object(sender_mod.Sender, "run"), \
                 mock.patch.object(sender_mod, "build_playlist", spy), \
                 mock.patch("builtins.print"):
                sender_mod.main(["--clip", str(clip), "--duration", "1"] + argv)
            self.assertEqual(seen[-1], want, argv)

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
