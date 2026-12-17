import math
import socket
import struct
import unittest
from unittest import mock

import bvh_reader
import bvh_udp_sender
import humanoid_pose
import joint_stream
import make_vmc_fixture as fixture
import mvn_udp_sender
import sender_faults
import vmc_osc
import vmc_udp_sender as vmc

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
    world = []
    local = []
    for joint in stream.skeleton.joints:
        parent = world[joint.parent] if joint.parent >= 0 else bvh_reader.IDENTITY
        target = (humanoid_pose.t_pose_rotation(joint.name)
                  if joint.name in humanoid_pose.T_POSE_AXES else parent)
        local.append(bvh_reader.quat_mul(humanoid_pose.conjugate(parent), target))
        world.append(target)
    return local


def bone_messages(datagrams):
    out = []
    for d in datagrams:
        out.extend(m for m in vmc_osc.decode(d) if m[0] == vmc.ADDRESS_BONE)
    return out


class OscTests(unittest.TestCase):
    def test_string_is_nul_terminated_and_padded_to_four_bytes(self):
        self.assertEqual(vmc_osc.encode_string("abc"), b"abc\x00")
        self.assertEqual(vmc_osc.encode_string("abcd"), b"abcd\x00\x00\x00\x00")
        self.assertEqual(vmc_osc.encode_string(""), b"\x00\x00\x00\x00")
        self.assertEqual(vmc_osc.encode_string("root"), b"root\x00\x00\x00\x00")

    def test_message_bytes(self):
        data = vmc_osc.encode_message("/VMC/Ext/OK", 1)
        self.assertEqual(data, b"/VMC/Ext/OK\x00" + b",i\x00\x00" + b"\x00\x00\x00\x01")
        data = vmc_osc.encode_message("/VMC/Ext/Bone/Pos", "Hips", 1.0, -2.0, 0.5, 0.0, 0.0, 0.0, 1.0)
        address = b"/VMC/Ext/Bone/Pos\x00\x00\x00"  # 17자 + NUL → 20
        tags = b",sfffffff\x00\x00\x00"  # 9자 + NUL → 12
        name = b"Hips\x00\x00\x00\x00"
        self.assertEqual(data[:20], address)
        self.assertEqual(data[20:32], tags)
        self.assertEqual(data[32:40], name)
        self.assertEqual(data[40:44], b"\x3f\x80\x00\x00")  # 1.0f big-endian
        self.assertEqual(data[44:48], b"\xc0\x00\x00\x00")  # -2.0f
        self.assertEqual(data[40:], struct.pack(">7f", 1.0, -2.0, 0.5, 0.0, 0.0, 0.0, 1.0))
        self.assertEqual(len(data), 20 + 12 + 8 + 28)

    def test_bundle_header_and_elements(self):
        a = vmc_osc.encode_message("/a", 1)
        b = vmc_osc.encode_message("/bb", 2.5)
        data = vmc_osc.encode_bundle([a, b])
        self.assertEqual(data[:8], b"#bundle\x00")
        self.assertEqual(data[8:16], b"\x00\x00\x00\x00\x00\x00\x00\x01")  # 바로
        self.assertEqual(data[16:20], struct.pack(">i", len(a)))
        self.assertEqual(data[20:20 + len(a)], a)
        self.assertEqual(vmc_osc.decode(data), [("/a", (1,)), ("/bb", (2.5,))])

    def test_pack_bundles_keeps_order_and_limit(self):
        messages = [vmc_osc.encode_message(f"/m/{i}", float(i)) for i in range(200)]
        bundles = vmc_osc.pack_bundles(messages, limit=300)
        self.assertGreater(len(bundles), 1)
        for b in bundles:
            self.assertLessEqual(len(b), 300)
        decoded = [m for b in bundles for m in vmc_osc.decode(b)]
        self.assertEqual([m[0] for m in decoded], [f"/m/{i}" for i in range(200)])
        # 다음 메시지가 들어갈 자리가 없을 때만 나눈다
        for b, nxt in zip(bundles, bundles[1:]):
            first = struct.unpack_from(">i", nxt, 16)[0]
            self.assertGreater(len(b) + 4 + first, 300)
        with self.assertRaises(ValueError):
            vmc_osc.pack_bundles([vmc_osc.encode_message("/x", "y" * 400)], limit=300)

    def test_decode_rejects_broken_packets(self):
        good = vmc_osc.encode_bundle([vmc_osc.encode_message("/a", "bc", 1, 2.0)])
        self.assertIsNotNone(vmc_osc.decode(good))
        self.assertIsNone(vmc_osc.decode(good[:-1]))  # 잘림
        self.assertIsNone(vmc_osc.decode(b"/a\x00\x01,i\x00\x00\x00\x00\x00\x01"))  # 패딩이 NUL이 아님
        self.assertIsNone(vmc_osc.decode(b"/a\x00\x00,x\x00\x00\x00\x00\x00\x01"))  # 모르는 형식
        self.assertIsNone(vmc_osc.decode(b"/a\x00\x00,ii\x00\x00\x00\x00\x01"))  # 인자 모자람
        nested = vmc_osc.encode_bundle([good])
        self.assertEqual(vmc_osc.decode(nested), vmc_osc.decode(good))
        deep = good
        for _ in range(vmc_osc.MAX_DEPTH):
            deep = vmc_osc.encode_bundle([deep])
        self.assertIsNone(vmc_osc.decode(deep))


class MappingTests(unittest.TestCase):
    def setUp(self):
        self.map = vmc.SkeletonMap.for_stream(STREAM)

    def test_bone_names_follow_humanoid_order_and_bvh_adapter_map(self):
        bones = self.map.bones(frame_of(STREAM, t_pose_locals(STREAM)))
        self.assertEqual([b.name for b in bones], [name for name, _ in vmc.BONES])
        self.assertEqual(len(bones), 21)

    def test_t_pose_frame_is_identity_for_every_bone(self):
        for b in self.map.bones(frame_of(STREAM, t_pose_locals(STREAM))):
            with self.subTest(bone=b.name):
                self.assertAlmostEqual(abs(b.rotation[3]), 1.0, places=6)
                for v in b.rotation[:3]:
                    self.assertAlmostEqual(v, 0.0, places=6)

    def test_t_pose_positions_are_unity_axes_in_meters(self):
        bones = {b.name: b.position for b in self.map.bones(frame_of(STREAM, t_pose_locals(STREAM)))}
        self.assertAlmostEqual(bones["Hips"][1], 0.91, places=6)  # 루트 위치 91 cm
        self.assertGreater(bones["Spine"][1], 0.0)  # 위 +Y
        self.assertLess(bones["LeftUpperLeg"][0], 0.0)  # 왼쪽 -X
        self.assertGreater(bones["RightUpperLeg"][0], 0.0)
        self.assertLess(bones["LeftUpperArm"][0], 0.0)

    def test_root_position_is_unity_meters(self):
        root, rotations = STREAM.pose(120)
        hips = self.map.bones(frame_of(STREAM, rotations, root))[0]
        self.assertEqual(hips.name, "Hips")
        for a, b in zip(hips.position, (-root[0] / 100, root[1] / 100, root[2] / 100)):
            self.assertAlmostEqual(a, b, places=9)

    def test_local_rotations_compose_to_mvn_world_orientation(self):
        # 같은 프레임의 MVN 분절 방향(전역, T자세 identity)과, 이 송신기의 로컬 회전을 부모 쪽부터 곱한 값이
        # 같은 회전이어야 한다(축만 다르다: Unity (x, y, z) = MVN (-y, z, x))
        root, rotations = STREAM.pose(120)
        frame = frame_of(STREAM, rotations, root)
        mvn_map = mvn_udp_sender.SkeletonMap.for_stream(STREAM)
        segments = mvn_map.segments(frame)
        joint_to_segment = {j: s for j, s in zip(mvn_map.segment_joints, segments) if j is not None}
        world = {}
        for (name, _), j, parent, bone in zip(vmc.BONES, self.map.bone_joints, self.map.parents,
                                              self.map.bones(frame)):
            world[j] = bone.rotation if parent is None else bvh_reader.quat_mul(world[parent], bone.rotation)
            re, i, jj, k = joint_to_segment[j].orientation
            # MVN → BVH (x, y, z, w) = (j, k, i, re), BVH → Unity (x, -y, -z, w)
            expected = (jj, -k, -i, re)
            dot = abs(sum(a * b for a, b in zip(world[j], expected)))
            with self.subTest(bone=name):
                self.assertGreater(dot, math.cos(math.radians(0.01) / 2))

    def test_occluded_bones_are_left_out(self):
        root, rotations = STREAM.pose(120)
        full = self.map.bones(frame_of(STREAM, rotations, root))
        confidences = [0.0 if n in sender_faults.JOINT_GROUPS["left-arm"] else 1.0 for n in NAMES]
        part = self.map.bones(frame_of(STREAM, rotations, root, confidences=confidences))
        missing = [b.name for b in full if b.name not in {p.name for p in part}]
        self.assertEqual(missing, ["LeftUpperArm", "LeftLowerArm", "LeftHand"])
        kept = {b.name: (b.position, b.rotation) for b in full}
        for b in part:
            self.assertEqual((b.position, b.rotation), kept[b.name])


class EncoderTests(unittest.TestCase):
    def test_frame_messages_and_bundle_sizes(self):
        root, rotations = STREAM.pose(120)
        datagrams = vmc.VmcEncoder([STREAM]).encode(frame_of(STREAM, rotations, root), 4.0)
        self.assertEqual(len(datagrams), 2)
        for d in datagrams:
            self.assertLessEqual(len(d), vmc_osc.MAX_DATAGRAM)
            self.assertTrue(d.startswith(b"#bundle\x00"))
        messages = [m for d in datagrams for m in vmc_osc.decode(d)]
        self.assertEqual(messages[0], ("/VMC/Ext/OK", (1,)))
        self.assertEqual(messages[1], ("/VMC/Ext/T", (4.0,)))
        self.assertEqual(messages[2], ("/VMC/Ext/Root/Pos", ("root", 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0)))
        bones = messages[3:]
        self.assertEqual([m[1][0] for m in bones], [name for name, _ in vmc.BONES])
        for address, args in bones:
            self.assertEqual(address, "/VMC/Ext/Bone/Pos")
            self.assertEqual(len(args), 8)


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
    return packets, lines, sender


def split_frames(datagrams):
    """데이터그램 목록 → 프레임마다 메시지 목록(/VMC/Ext/OK에서 나눈다)."""
    frames = []
    for d in datagrams:
        for m in vmc_osc.decode(d):
            if m[0] == vmc.ADDRESS_OK:
                frames.append([])
            frames[-1].append(m)
    return frames


class SenderTests(unittest.TestCase):
    def test_sends_bundles_per_frame_with_time_since_first_frame(self):
        packets, _, sender = run_sender(vmc.vmc_encoders, 31)
        self.assertEqual(sender.frames_sent, 31)
        self.assertEqual(len(packets), 62)  # 프레임마다 번들 2개, 뼈대 패킷 없음
        frames = split_frames(packets)
        self.assertEqual(len(frames), 31)
        for i, messages in enumerate(frames):
            self.assertEqual(messages[1][0], vmc.ADDRESS_TIME)
            self.assertAlmostEqual(messages[1][1][0], i * STREAM.frame_time, delta=1e-3)
            self.assertEqual(len(messages), 3 + 21)

    def test_faults_match_bvh_sender_for_the_same_seed(self):
        bvh_packets, bvh_log, _ = run_sender(bvh_udp_sender.joint_stream_encoders, 300, seed=5, start=40)
        vmc_packets, vmc_log, _ = run_sender(vmc.vmc_encoders, 300, seed=5, start=40)
        self.assertEqual(vmc_log, bvh_log)
        self.assertTrue(any('"occlusion"' in line for line in bvh_log))
        bvh_frames = [p for p in map(joint_stream.decode, bvh_packets) if isinstance(p, joint_stream.Frame)]
        frames = split_frames(vmc_packets)
        self.assertEqual(len(frames), len(bvh_frames))
        self.assertLess(len(frames), 300)  # 끊김으로 빠진 프레임
        # 가림: BVH 프레임에서 신뢰도 0인 왼팔 관절이 있는 프레임만 뼈가 18개다
        arm = [NAMES.index(n) for n in sender_faults.JOINT_GROUPS["left-arm"]]
        for f, messages in zip(bvh_frames, frames):
            occluded = any(f.confidences[i] == 0 for i in arm)
            bones = [m for m in messages if m[0] == vmc.ADDRESS_BONE]
            self.assertEqual(len(bones), 18 if occluded else 21)
        self.assertTrue(any(len(m) == 3 + 18 for m in frames))

    def test_default_and_single_datagram_encoders_are_unchanged(self):
        packets, _, _ = run_sender(bvh_udp_sender.joint_stream_encoders, 3)
        default, _, _ = run_sender(lambda playlist: {}, 3)
        self.assertEqual(packets, default)
        self.assertIsInstance(joint_stream.decode(default[0]), joint_stream.Skeleton)
        mvn_packets, _, _ = run_sender(mvn_udp_sender.mvn_encoders, 3)
        self.assertEqual(len(mvn_packets), 3)  # bytes 하나는 바이트 단위로 쪼개지 않는다

    def test_list_encoder_sends_each_datagram_in_order(self):
        def encoders(playlist):
            return {"encode_frame": lambda f: [b"a%d" % f.sequence, bytearray(b"b")], "encode_skeleton": None}
        packets, _, sender = run_sender(encoders, 2)
        self.assertEqual(packets, [b"a0", bytearray(b"b"), b"a1", bytearray(b"b")])
        self.assertEqual(sender.frames_sent, 2)


class FixtureTests(unittest.TestCase):
    def test_committed_fixture_matches_sender_output(self):
        # 다르면 python3 Tools/make_vmc_fixture.py 로 다시 만든다.
        for name, data in fixture.build().items():
            with self.subTest(name=name):
                self.assertEqual((fixture.FIXTURE_DIR / name).read_bytes(), data)

    def test_fixture_holds_the_same_frame_in_both_formats(self):
        files = fixture.build()
        frame = joint_stream.decode(files[fixture.FRAME_FILE])
        self.assertEqual(frame.sequence, fixture.SEQUENCE)
        datagrams = [files[name] for name in fixture.BUNDLE_FILES]
        messages = [m for d in datagrams for m in vmc_osc.decode(d)]
        self.assertEqual(messages[1], (vmc.ADDRESS_TIME, (fixture.TIME_SECONDS,)))
        bones = bone_messages(datagrams)
        self.assertEqual(len(bones), 21)
        hips = bones[0][1]
        self.assertEqual(hips[0], "Hips")
        expected = vmc.to_unity_position(frame.root_position)
        for a, b in zip(hips[1:4], expected):
            self.assertAlmostEqual(a, b, places=5)


class CliTests(unittest.TestCase):
    def test_defaults_to_vmc_port_without_skeleton_packets(self):
        with mock.patch.object(bvh_udp_sender, "UdpTransport") as transport, \
             mock.patch.object(bvh_udp_sender.Sender, "run") as run, \
             mock.patch("builtins.print"):
            vmc.main(["--clip", str(CLIP), "--duration", "1"])
        transport.assert_called_once_with("127.0.0.1", 39539)
        run.assert_called_once_with(duration=1.0, max_frames=None)

    def test_has_no_source_id_option(self):
        with self.assertRaises(SystemExit), mock.patch("sys.stderr"):
            vmc.main(["--source-id", "x"])


class UdpTests(unittest.TestCase):
    def test_bundles_arrive_over_loopback(self):
        receiver = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        receiver.bind(("127.0.0.1", 0))
        receiver.settimeout(2.0)
        port = receiver.getsockname()[1]
        try:
            playlist = bvh_udp_sender.Playlist([load_stream()])
            transport = bvh_udp_sender.UdpTransport("127.0.0.1", port)
            s = bvh_udp_sender.Sender(playlist, transport, **vmc.vmc_encoders(playlist))
            s.run(max_frames=2)
            transport.close()
            got = [receiver.recvfrom(65535)[0] for _ in range(4)]
        finally:
            receiver.close()
        self.assertEqual(len(split_frames(got)), 2)
        self.assertEqual(len(bone_messages(got)), 42)


if __name__ == "__main__":
    unittest.main()
