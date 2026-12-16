import struct
import unittest

import joint_stream
import make_retarget_recording as recording


def split_packets(data):
    packets = []
    offset = 0
    while offset < len(data):
        (length,) = struct.unpack_from("<H", data, offset)
        offset += 2
        packets.append(data[offset : offset + length])
        offset += length
    return packets


class RetargetRecordingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.files = recording.build_fixture()

    def test_committed_fixture_matches_current_output(self):
        # C# PlayMode 테스트(RetargetTests)가 읽는 고정값이 지금 송신기 코드가 만드는 바이트와 같은지 확인한다.
        # 다르면 python3 Tools/make_retarget_recording.py 로 다시 만든다.
        for name, data in self.files.items():
            with self.subTest(name):
                self.assertEqual((recording.FIXTURE_DIR / name).read_bytes(), data)

    def test_recording_is_skeleton_then_frames_in_order(self):
        packets = split_packets(self.files[recording.RECORDING_FILE])
        self.assertEqual(joint_stream.peek_type(packets[0]), joint_stream.TYPE_SKELETON)
        frames = [joint_stream.decode(p) for p in packets[1:]]
        self.assertEqual([f.sequence for f in frames], list(range(0, 1901, recording.FIXTURE_STEP)))

    def test_directions_are_unit_vectors_for_every_frame_and_segment(self):
        lines = self.files[recording.DIRECTIONS_FILE].decode("ascii").splitlines()
        self.assertEqual(len(lines), 64 * len(recording.SEGMENTS))
        for line in lines:
            x, y, z = (float(v) for v in line.split()[3:])
            self.assertAlmostEqual(x * x + y * y + z * z, 1.0, places=4)


if __name__ == "__main__":
    unittest.main()
