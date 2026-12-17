import math
import socket
import unittest
from unittest import mock

import bvh_reader
import bvh_udp_sender
import joint_stream
import make_mvn_fixture as fixture
import mvn_stream
import mvn_udp_sender as mvn
import sender_faults

CLIP = bvh_udp_sender.DEFAULT_CLIPS[0]


def load_stream():
    return bvh_udp_sender.ClipStream(bvh_reader.load(CLIP), "test")


STREAM = load_stream()
NAMES = [j.name for j in STREAM.skeleton.joints]


def frame_of(stream, rotations, root=(0.0, 91.0, 0.0), sequence=0, confidences=None):
    return joint_stream.Frame("test", stream.skeleton.skeleton_id, sequence, 0, root,
                              list(rotations), confidences or [1.0] * len(rotations))


def t_pose_locals(stream):
    """이은 관절마다 세계 회전이 T자세 회전이 되는 로컬 회전."""
    joints = stream.skeleton.joints
    world = []
    local = []
    for joint in joints:
        parent = world[joint.parent] if joint.parent >= 0 else bvh_reader.IDENTITY
        target = mvn.t_pose_rotation(joint.name) if joint.name in mvn.T_POSE_AXES else parent
        local.append(bvh_reader.quat_mul((-parent[0], -parent[1], -parent[2], parent[3]), target))
        world.append(target)
    return local


def rotate_wxyz(q, v):
    return bvh_reader.quat_rotate((q[1], q[2], q[3], q[0]), v)


class FormatTests(unittest.TestCase):
    def test_header_bytes(self):
        segments = [mvn_stream.Segment(1, (1.0, 2.0, 3.0), (1.0, 0.0, 0.0, 0.0))]
        data = mvn_stream.encode(0x01020304, 0x0A0B0C0D, segments)
        self.assertEqual(
            data[:24],
            b"MXTP02"                # ID 문자열
            + b"\x01\x02\x03\x04"    # 표본 번호 (big-endian)
            + b"\x80"                # 데이터그램 번호: 마지막
            + b"\x01"                # 항목 수
            + b"\x0a\x0b\x0c\x0d"    # 시각 ms
            + b"\x00"                # 캐릭터 ID
            + b"\x17"                # 몸 분절 23
            + b"\x00\x00"            # 소품, 손가락
            + b"\x00\x00"            # 예비
            + b"\x00\x20",           # 페이로드 32
        )
        self.assertEqual(data[24:28], b"\x00\x00\x00\x01")  # 분절 ID i32
        self.assertEqual(data[28:32], b"\x3f\x80\x00\x00")  # x = 1.0f big-endian
        self.assertEqual(len(data), 24 + 32)

    def test_decode_round_trip_and_rejects_bad_packets(self):
        segments = [mvn_stream.Segment(5, (1.0, 2.0, 3.0), (0.5, 0.5, 0.5, 0.5))]
        data = mvn_stream.encode(7, 99, segments)
        d = mvn_stream.decode(data)
        self.assertEqual((d.sample_counter, d.time_ms, d.datagram_counter, d.body_segments), (7, 99, 0x80, 23))
        self.assertEqual(d.segments, segments)
        self.assertIsNone(mvn_stream.decode(b"MXTP01" + data[6:]))
        self.assertIsNone(mvn_stream.decode(data[:-1]))
        self.assertIsNone(mvn_stream.decode(data[:20]))


class MappingTests(unittest.TestCase):
    def setUp(self):
        self.map = mvn.SkeletonMap.for_stream(STREAM)

    def test_all_23_segments_with_id_index_plus_one(self):
        root, rotations = STREAM.pose(120)
        data = mvn.MvnEncoder([STREAM]).encode(frame_of(STREAM, rotations, root), 0)
        self.assertEqual(len(data), 760)
        d = mvn_stream.decode(data)
        self.assertEqual([s.segment_id for s in d.segments], list(range(1, 24)))

    def test_t_pose_is_identity_for_every_segment(self):
        segments = self.map.segments(frame_of(STREAM, t_pose_locals(STREAM)))
        self.assertEqual(len(segments), 23)
        for s in segments:
            with self.subTest(segment=mvn_stream.SEGMENT_NAMES[s.segment_id - 1]):
                self.assertAlmostEqual(abs(s.orientation[0]), 1.0, places=6)
                for v in s.orientation[1:]:
                    self.assertAlmostEqual(v, 0.0, places=6)

    def test_t_pose_positions_are_z_up_facing_x(self):
        segments = {mvn_stream.SEGMENT_NAMES[s.segment_id - 1]: s.position
                    for s in self.map.segments(frame_of(STREAM, t_pose_locals(STREAM)))}
        self.assertGreater(segments["Head"][2], segments["Pelvis"][2])  # 위 +Z
        self.assertGreater(segments["LeftHand"][1], segments["RightHand"][1])  # 왼쪽 +Y
        self.assertGreater(segments["LeftToe"][0], segments["LeftFoot"][0])  # 정면 +X
        self.assertGreater(segments["Pelvis"][2], 85.0)  # cm

    def test_orientation_matches_bone_direction_in_a_clip_frame(self):
        # T자세에서 위팔은 ±Y, 다리와 몸통은 ∓Z를 따라간다. 분절 방향으로 그 축을 돌리면 다음 분절 쪽이어야 한다
        root, rotations = STREAM.pose(120)
        segments = {mvn_stream.SEGMENT_NAMES[s.segment_id - 1]: s
                    for s in self.map.segments(frame_of(STREAM, rotations, root))}
        bones = [("LeftUpperArm", "LeftForeArm", (0, 1, 0)), ("RightUpperArm", "RightForeArm", (0, -1, 0)),
                 ("LeftForeArm", "LeftHand", (0, 1, 0)), ("RightUpperLeg", "RightLowerLeg", (0, 0, -1)),
                 ("LeftLowerLeg", "LeftFoot", (0, 0, -1)), ("T8", "Neck", (0, 0, 1))]
        for a, b, axis in bones:
            with self.subTest(bone=a):
                d = [segments[b].position[i] - segments[a].position[i] for i in range(3)]
                length = math.sqrt(sum(v * v for v in d))
                actual = rotate_wxyz(segments[a].orientation, axis)
                cos = sum(actual[i] * d[i] / length for i in range(3))
                self.assertGreater(cos, math.cos(math.radians(3.0)))

    def test_unmapped_segments_copy_ancestor_orientation(self):
        root, rotations = STREAM.pose(120)
        s = self.map.segments(frame_of(STREAM, rotations, root))
        self.assertEqual(s[1].orientation, s[0].orientation)  # L5 = Pelvis
        self.assertEqual(s[3].orientation, s[2].orientation)  # T12 = L3
        mid = tuple((s[0].position[i] + s[2].position[i]) / 2 for i in range(3))
        self.assertEqual(s[1].position, mid)

    def test_occluded_segments_are_left_out(self):
        root, rotations = STREAM.pose(120)
        full = self.map.segments(frame_of(STREAM, rotations, root))
        confidences = [0.0 if n in sender_faults.JOINT_GROUPS["left-arm"] else 1.0 for n in NAMES]
        part = self.map.segments(frame_of(STREAM, rotations, root, confidences=confidences))
        ids = [s.segment_id for s in part]
        self.assertEqual(sorted(set(range(1, 24)) - set(ids)), [13, 14, 15])  # 왼 위팔, 아래팔, 손
        self.assertEqual(part, [s for s in full if s.segment_id in ids])
        d = mvn_stream.decode(mvn_stream.encode(0, 0, part))
        self.assertEqual(len(d.segments), 20)
        self.assertEqual(d.payload_size, 20 * 32)
        self.assertEqual(d.body_segments, 23)

    def test_occluded_source_joint_drops_unmapped_segment_too(self):
        root, rotations = STREAM.pose(120)
        confidences = [0.0 if n == "Spine" else 1.0 for n in NAMES]
        ids = [s.segment_id for s in self.map.segments(frame_of(STREAM, rotations, root, confidences=confidences))]
        self.assertNotIn(3, ids)  # L3
        self.assertNotIn(4, ids)  # T12는 L3 방향을 쓴다
        self.assertEqual(len(ids), 21)


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


def run_sender(encoders, frames, seed=None, start=0):
    playlist = bvh_udp_sender.Playlist([load_stream()])
    lines = []
    stages = None
    if seed is not None:
        log = sender_faults.FaultLog(lines.append, lambda: 0)
        skeletons = {s.skeleton.skeleton_id: [j.name for j in s.skeleton.joints] for s in playlist.streams}
        stages = sender_faults.build_stages(
            sender_faults.parse_dropout("0.1:0.3"), [sender_faults.parse_occlusion("left-arm:0.2:0.5")],
            seed, playlist.streams[0].frame_time, skeletons, log=log,
            jitters=[sender_faults.parse_jitter("all:2")])
    packets = []
    clock = FakeClock()
    sender = bvh_udp_sender.Sender(playlist, packets.append, stages=stages, clock=clock, sleep=clock.sleep,
                                   t0_clock=lambda: int(clock.now * 1e6), spin=0.0, **encoders(playlist))
    if start:
        sender.skip(start)
    sender.run(max_frames=frames)
    return packets, lines


class SenderTests(unittest.TestCase):
    def test_sample_counter_is_sequence_and_time_is_ms_since_first_frame(self):
        packets, _ = run_sender(mvn.mvn_encoders, 31)
        datagrams = [mvn_stream.decode(p) for p in packets]
        self.assertEqual(len(datagrams), 31)  # 뼈대 패킷 없음
        self.assertEqual([d.sample_counter for d in datagrams], list(range(31)))
        frame_ms = STREAM.frame_time * 1000
        for i, d in enumerate(datagrams):
            self.assertLessEqual(abs(d.time_ms - i * frame_ms), 1.0)
        self.assertEqual(datagrams[0].time_ms, 0)

    def test_faults_match_bvh_sender_for_the_same_seed(self):
        bvh_packets, bvh_log = run_sender(bvh_udp_sender.joint_stream_encoders, 300, seed=5, start=40)
        mvn_packets, mvn_log = run_sender(mvn.mvn_encoders, 300, seed=5, start=40)
        self.assertEqual(mvn_log, bvh_log)
        self.assertTrue(any('"occlusion"' in line for line in bvh_log))
        bvh_frames = [p for p in map(joint_stream.decode, bvh_packets) if isinstance(p, joint_stream.Frame)]
        datagrams = [mvn_stream.decode(p) for p in mvn_packets]
        self.assertEqual([d.sample_counter for d in datagrams], [f.sequence for f in bvh_frames])
        self.assertLess(len(datagrams), 300)  # 끊김으로 빠진 표본
        # 가림: BVH 프레임에서 신뢰도 0인 왼팔 관절이 있는 표본만 분절 20개다
        arm = [NAMES.index(n) for n in sender_faults.JOINT_GROUPS["left-arm"]]
        for f, d in zip(bvh_frames, datagrams):
            occluded = any(f.confidences[i] == 0 for i in arm)
            self.assertEqual(len(d.segments), 20 if occluded else 23)
        self.assertTrue(any(len(d.segments) == 20 for d in datagrams))

    def test_default_encoder_is_still_joint_stream(self):
        packets, _ = run_sender(bvh_udp_sender.joint_stream_encoders, 3)
        default, _ = run_sender(lambda playlist: {}, 3)
        self.assertEqual(packets, default)
        self.assertIsInstance(joint_stream.decode(default[0]), joint_stream.Skeleton)


class FixtureTests(unittest.TestCase):
    def test_committed_fixture_matches_sender_output(self):
        # 다르면 python3 Tools/make_mvn_fixture.py 로 다시 만든다.
        for name, data in fixture.build().items():
            with self.subTest(name=name):
                self.assertEqual((fixture.FIXTURE_DIR / name).read_bytes(), data)

    def test_fixture_holds_the_same_frame_in_both_formats(self):
        files = fixture.build()
        frame = joint_stream.decode(files[fixture.FRAME_FILE])
        datagram = mvn_stream.decode(files[fixture.DATAGRAM_FILE])
        self.assertEqual(datagram.sample_counter, frame.sequence)
        self.assertEqual(len(datagram.segments), 23)
        self.assertEqual(datagram.time_ms, fixture.TIME_MS)
        # 프레임의 루트 위치(Hips, BVH cm)가 Pelvis 위치(MVN cm)다
        self.assertEqual(datagram.segments[0].position,
                         tuple(float(v) for v in mvn.to_mvn_position(frame.root_position)))


class CliTests(unittest.TestCase):
    def test_defaults_to_mvn_port_without_skeleton_packets(self):
        with mock.patch.object(bvh_udp_sender, "UdpTransport") as transport, \
             mock.patch.object(bvh_udp_sender.Sender, "run") as run, \
             mock.patch("builtins.print"):
            mvn.main(["--clip", str(CLIP), "--duration", "1"])
        transport.assert_called_once_with("127.0.0.1", 9763)
        run.assert_called_once_with(duration=1.0, max_frames=None)

    def test_has_no_source_id_option(self):
        with self.assertRaises(SystemExit), mock.patch("sys.stderr"):
            mvn.main(["--source-id", "x"])


class UdpTests(unittest.TestCase):
    def test_datagrams_arrive_over_loopback(self):
        receiver = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        receiver.bind(("127.0.0.1", 0))
        receiver.settimeout(2.0)
        port = receiver.getsockname()[1]
        try:
            playlist = bvh_udp_sender.Playlist([load_stream()])
            transport = bvh_udp_sender.UdpTransport("127.0.0.1", port)
            s = bvh_udp_sender.Sender(playlist, transport, **mvn.mvn_encoders(playlist))
            s.run(max_frames=3)
            transport.close()
            got = [mvn_stream.decode(receiver.recvfrom(65535)[0]) for _ in range(3)]
        finally:
            receiver.close()
        self.assertEqual([d.sample_counter for d in got], [0, 1, 2])


if __name__ == "__main__":
    unittest.main()
