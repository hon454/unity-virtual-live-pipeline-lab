import math
import struct
import unittest

import joint_stream
import make_boundary_recording as mod


def packets_of(data):
    out, i = [], 0
    while i < len(data):
        (length,) = struct.unpack_from("<H", data, i)
        out.append(data[i + 2:i + 2 + length])
        i += 2 + length
    return out


class RecordTests(unittest.TestCase):
    def frames(self, root_blend):
        data, boundary = mod.record(before_seconds=0.5, after_seconds=0.5, root_blend=root_blend)
        packets = packets_of(data)
        self.assertEqual(joint_stream.peek_type(packets[0]), joint_stream.TYPE_SKELETON)
        skeletons = {joint_stream.decode(p).skeleton_id for p in packets
                     if joint_stream.peek_type(p) == joint_stream.TYPE_SKELETON}
        frames = [joint_stream.decode(p) for p in packets if joint_stream.peek_type(p) == joint_stream.TYPE_FRAME]
        self.assertEqual(len(skeletons), 2, "the two clips' skeletons are both in the recording")
        self.assertEqual([f.sequence for f in frames], list(range(boundary - 15, boundary + 15)))
        return frames, boundary

    def test_default_jumps_to_the_short_clips_place_at_the_boundary(self):
        frames, boundary = self.frames(False)
        steps = {f.sequence: math.hypot(f.root_position[0] - p.root_position[0], f.root_position[2] - p.root_position[2])
                 for p, f in zip(frames, frames[1:])}
        self.assertGreater(steps[boundary], 250.0)  # 2.7 m(센티미터)
        self.assertLess(max(v for k, v in steps.items() if k != boundary), 10.0)

    def test_root_blend_has_no_jump(self):
        frames, _ = self.frames(True)
        steps = [math.hypot(f.root_position[0] - p.root_position[0], f.root_position[2] - p.root_position[2])
                 for p, f in zip(frames, frames[1:])]
        self.assertLess(max(steps), 10.0)


if __name__ == "__main__":
    unittest.main()
