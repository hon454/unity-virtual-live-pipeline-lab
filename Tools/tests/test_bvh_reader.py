import math
import unittest

import bvh_reader
from bvh_udp_sender import DEFAULT_CLIPS

SHORT, LONG = DEFAULT_CLIPS

EXPECTED_JOINTS = [
    ("joint_Root", -1), ("Hips", 0), ("Spine", 1), ("Chest", 2), ("Neck", 3), ("Head", 4),
    ("Shoulder_L", 3), ("UpperArm_L", 6), ("LowerArm_L", 7), ("Hand_L", 8),
    ("Shoulder_R", 3), ("UpperArm_R", 10), ("LowerArm_R", 11), ("Hand_R", 12),
    ("UpperLeg_L", 1), ("LowerLeg_L", 14), ("Foot_L", 15), ("Toes_L", 16),
    ("UpperLeg_R", 1), ("LowerLeg_R", 18), ("Foot_R", 19), ("Toes_R", 20),
]
ZXY = ["Xposition", "Yposition", "Zposition", "Zrotation", "Xrotation", "Yrotation"]

SMALL = """HIERARCHY
ROOT Hips
{
  OFFSET 1 2 3
  CHANNELS 6 Xposition Yposition Zposition Yrotation Xrotation Zrotation
  JOINT Spine
  {
    OFFSET 0 10 0
    CHANNELS 3 Xrotation Yrotation Zrotation
    End Site
    {
      OFFSET 0 5 0
    }
  }
}
MOTION
Frames: 2
Frame Time: 0.04
0 90 0 0 0 0 10 20 30
5 91 0 90 0 0 0 0 0
"""


def assert_quat_close(test, a, b, places=6):
    # q와 -q는 같은 회전이다
    sign = 1.0 if sum(x * y for x, y in zip(a, b)) >= 0 else -1.0
    for x, y in zip(a, b):
        test.assertAlmostEqual(x, sign * y, places=places)


class BandaiClipTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.short = bvh_reader.load(SHORT)
        cls.long = bvh_reader.load(LONG)

    def test_hierarchy(self):
        for clip in (self.short, self.long):
            self.assertEqual([(j.name, j.parent) for j in clip.joints], EXPECTED_JOINTS)

    def test_channel_order(self):
        for clip in (self.short, self.long):
            for joint in clip.joints:
                self.assertEqual(joint.channels, ZXY, joint.name)
            self.assertEqual([j.channel_start for j in clip.joints], [i * 6 for i in range(22)])
            self.assertEqual(clip.channel_count, 132)

    def test_frame_count_and_rate(self):
        self.assertEqual(self.short.frame_count, 1901)
        self.assertEqual(self.long.frame_count, 4751)
        for clip in (self.short, self.long):
            self.assertAlmostEqual(clip.frame_time, 0.0333333)
            self.assertTrue(all(len(f) == 132 for f in clip.frames))

    def test_offsets(self):
        hips = self.short.joints[1]
        self.assertEqual(hips.offset, (-11.2566, 91.3362, 32.6117))
        self.assertEqual(self.short.joints[2].offset, (15.7357, 0.0, 0.0))

    def test_motion_root_is_hips(self):
        # joint_Root은 고정이고 Hips의 위치 채널이 몸의 이동을 싣는다
        self.assertEqual(bvh_reader.motion_root_index(self.short), 1)
        self.assertEqual(bvh_reader.motion_root_index(self.long), 1)

    def test_world_position_of_hips_equals_its_channels(self):
        frame = self.short.frames[0]
        position = bvh_reader.world_position(self.short, frame, 1)
        for got, want in zip(position, frame[6:9]):
            self.assertAlmostEqual(got, want, places=4)


class ParserTests(unittest.TestCase):
    def test_small_file(self):
        clip = bvh_reader.parse(SMALL)
        self.assertEqual([(j.name, j.parent) for j in clip.joints], [("Hips", -1), ("Spine", 0)])
        self.assertEqual(clip.joints[0].channels[3:], ["Yrotation", "Xrotation", "Zrotation"])
        self.assertEqual(clip.joints[1].channel_start, 6)
        self.assertEqual(clip.frame_count, 2)
        self.assertEqual(clip.frame_time, 0.04)
        self.assertEqual(clip.frames[1][:4], [5.0, 91.0, 0.0, 90.0])

    def test_rejects_wrong_value_count(self):
        broken = SMALL.replace("5 91 0 90 0 0 0 0 0", "5 91 0 90 0 0 0 0")
        with self.assertRaises(bvh_reader.BvhError):
            bvh_reader.parse(broken)

    def test_rejects_unknown_channel(self):
        with self.assertRaises(bvh_reader.BvhError):
            bvh_reader.parse(SMALL.replace("Xrotation Yrotation Zrotation", "Xrotation Yrotation Wrotation"))

    def test_position_channels_replace_offset(self):
        clip = bvh_reader.parse(SMALL)
        position, rotation = bvh_reader.joint_local(clip.joints[0], clip.frames[1])
        self.assertEqual(position, (5.0, 91.0, 0.0))
        assert_quat_close(self, rotation, (0.0, math.sin(math.pi / 4), 0.0, math.cos(math.pi / 4)))
        # 위치 채널이 없는 관절은 OFFSET이다
        self.assertEqual(bvh_reader.joint_local(clip.joints[1], clip.frames[1])[0], (0.0, 10.0, 0.0))


class EulerTests(unittest.TestCase):
    def test_single_axes(self):
        h = math.sqrt(0.5)
        assert_quat_close(self, bvh_reader.euler_to_quat(["Xrotation"], [90]), (h, 0, 0, h))
        assert_quat_close(self, bvh_reader.euler_to_quat(["Yrotation"], [90]), (0, h, 0, h))
        assert_quat_close(self, bvh_reader.euler_to_quat(["Zrotation"], [90]), (0, 0, h, h))

    def test_channel_order_is_applied_left_to_right(self):
        # ZXY: R = Rz * Rx * Ry. 벡터에 Ry가 먼저, Rz가 마지막에 적용된다.
        q = bvh_reader.euler_to_quat(["Zrotation", "Xrotation", "Yrotation"], [90, 90, 0])
        v = bvh_reader.quat_rotate(q, (0.0, 1.0, 0.0))
        # Rx(90): (0,1,0) -> (0,0,1). Rz(90): (0,0,1) -> (0,0,1)
        for got, want in zip(v, (0.0, 0.0, 1.0)):
            self.assertAlmostEqual(got, want)
        q = bvh_reader.euler_to_quat(["Zrotation", "Xrotation", "Yrotation"], [90, 0, 90])
        v = bvh_reader.quat_rotate(q, (0.0, 0.0, 1.0))
        # Ry(90): (0,0,1) -> (1,0,0). Rz(90): (1,0,0) -> (0,1,0)
        for got, want in zip(v, (0.0, 1.0, 0.0)):
            self.assertAlmostEqual(got, want)

    def test_matches_rotation_matrix_product(self):
        def matrix(axis, deg):
            c, s = math.cos(math.radians(deg)), math.sin(math.radians(deg))
            if axis == "Xrotation":
                return [[1, 0, 0], [0, c, -s], [0, s, c]]
            if axis == "Yrotation":
                return [[c, 0, s], [0, 1, 0], [-s, 0, c]]
            return [[c, -s, 0], [s, c, 0], [0, 0, 1]]

        def mul(a, b):
            return [[sum(a[i][k] * b[k][j] for k in range(3)) for j in range(3)] for i in range(3)]

        order = ["Zrotation", "Xrotation", "Yrotation"]
        angles = [-95.9177, 77.2081, 94.2109]
        m = mul(mul(matrix(order[0], angles[0]), matrix(order[1], angles[1])), matrix(order[2], angles[2]))
        q = bvh_reader.euler_to_quat(order, angles)
        for v in ((1, 0, 0), (0, 1, 0), (0, 0, 1)):
            rotated = bvh_reader.quat_rotate(q, v)
            expected = [sum(m[i][k] * v[k] for k in range(3)) for i in range(3)]
            for got, want in zip(rotated, expected):
                self.assertAlmostEqual(got, want)
        self.assertAlmostEqual(sum(x * x for x in q), 1.0)


if __name__ == "__main__":
    unittest.main()
