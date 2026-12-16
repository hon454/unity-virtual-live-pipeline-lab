import struct
import unittest

import joint_stream
import make_joint_stream_fixture as fixture


def sample_skeleton():
    joints = [
        joint_stream.Joint("Hips", -1, (0.0, 95.5, 0.0)),
        joint_stream.Joint("Spine", 0, (0.0, 10.25, -1.0)),
        joint_stream.Joint("頭", 1, (0.0, 30.0, 0.0)),
    ]
    return joint_stream.Skeleton("bvh-recorded", 0xA1B2C3D4, joints)


def sample_frame():
    return joint_stream.Frame(
        source_id="bvh-recorded",
        skeleton_id=7,
        sequence=0xFFFFFFFF,
        t0_micros=1_234_567_890_123,
        root_position=(-12.5, 98.25, 3.0),
        rotations=[(0.0, 0.0, 0.0, 1.0), (0.5, -0.5, 0.5, 0.5)],
        confidences=[1.0, 0.0],
    )


class LayoutTests(unittest.TestCase):
    """ARCHITECTURE.md "UDP 패킷"의 바이트 배치를 손으로 짠 바이트와 비교한다."""

    def test_skeleton_bytes(self):
        data = joint_stream.encode_skeleton(sample_skeleton())
        expected = (
            b"VLJS" + bytes([1, 1]) + struct.pack("<I", 0xA1B2C3D4) + bytes([12]) + b"bvh-recorded"
            + struct.pack("<H", 3)
            + bytes([4]) + b"Hips" + struct.pack("<h3f", -1, 0.0, 95.5, 0.0)
            + bytes([5]) + b"Spine" + struct.pack("<h3f", 0, 0.0, 10.25, -1.0)
            + bytes([3]) + "頭".encode("utf-8") + struct.pack("<h3f", 1, 0.0, 30.0, 0.0)
        )
        self.assertEqual(data, expected)

    def test_frame_bytes(self):
        data = joint_stream.encode_frame(sample_frame())
        expected = (
            b"VLJS" + bytes([1, 2]) + struct.pack("<I", 7) + bytes([12]) + b"bvh-recorded"
            + struct.pack("<I", 0xFFFFFFFF) + struct.pack("<Q", 1_234_567_890_123)
            + struct.pack("<3f", -12.5, 98.25, 3.0) + struct.pack("<H", 2)
            + struct.pack("<4f", 0.0, 0.0, 0.0, 1.0) + bytes([255])
            + struct.pack("<4f", 0.5, -0.5, 0.5, 0.5) + bytes([0])
        )
        self.assertEqual(data, expected)

    def test_bandai_frame_fits_mtu(self):
        frame = fixture.build()[fixture.FRAME_FILE]
        # 머리 11 + 소스 ID 12 + 26 + 22관절 x 17
        self.assertEqual(len(frame), 11 + 12 + 26 + 22 * 17)
        self.assertLessEqual(len(frame), joint_stream.MTU_BUDGET)


class RoundTripTests(unittest.TestCase):
    def test_skeleton(self):
        original = sample_skeleton()
        decoded = joint_stream.decode(joint_stream.encode_skeleton(original))
        self.assertEqual(decoded, original)

    def test_frame(self):
        original = sample_frame()
        decoded = joint_stream.decode(joint_stream.encode_frame(original))
        self.assertEqual(decoded, original)

    def test_confidence_rounding(self):
        self.assertEqual(joint_stream.encode_confidence(0.5), 128)  # 127.5 -> 짝수 쪽
        self.assertEqual(joint_stream.encode_confidence(-1.0), 0)
        self.assertEqual(joint_stream.encode_confidence(2.0), 255)
        self.assertEqual(joint_stream.encode_confidence(float("nan")), 0)


class MalformedTests(unittest.TestCase):
    def test_rejects(self):
        frame = joint_stream.encode_frame(sample_frame())
        skeleton = joint_stream.encode_skeleton(sample_skeleton())
        cases = {
            "empty": b"",
            "bad magic": b"XLJS" + frame[4:],
            "bad version": frame[:4] + bytes([2]) + frame[5:],
            "bad type": frame[:5] + bytes([9]) + frame[6:],
            "truncated frame": frame[:-1],
            "trailing frame": frame + b"\0",
            "truncated skeleton": skeleton[:-1],
            "trailing skeleton": skeleton + b"\0",
        }
        for name, data in cases.items():
            with self.subTest(name):
                self.assertIsNone(joint_stream.decode(data))

    def test_encoder_rejects_bad_input(self):
        with self.assertRaises(ValueError):
            joint_stream.encode_skeleton(joint_stream.Skeleton("", 1, []))
        with self.assertRaises(ValueError):
            joint_stream.encode_skeleton(
                joint_stream.Skeleton("s", 1, [joint_stream.Joint("a", 0, (0, 0, 0))])
            )
        with self.assertRaises(ValueError):
            joint_stream.encode_skeleton(
                joint_stream.Skeleton("s", 1, [joint_stream.Joint("x" * 65, -1, (0, 0, 0))])
            )


class FixtureTests(unittest.TestCase):
    def test_committed_fixture_matches_sender_output(self):
        # C# EditMode 테스트가 읽는 고정값이 지금 송신기 코드가 만드는 바이트와 같은지 확인한다.
        # 다르면 python3 Tools/make_joint_stream_fixture.py 로 다시 만든다.
        for name, data in fixture.build().items():
            with self.subTest(name):
                self.assertEqual((fixture.FIXTURE_DIR / name).read_bytes(), data)


if __name__ == "__main__":
    unittest.main()
