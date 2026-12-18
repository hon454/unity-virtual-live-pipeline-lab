"""웹캠 추적기의 패킷 인코딩, 결과 옮기기, 통계, 모델 받기, 합성 고정값 테스트. MediaPipe 없이 돈다."""

import base64
import hashlib
import importlib.util
import io
import struct
import sys
import tempfile
import unittest
from unittest import mock
from contextlib import redirect_stdout
from dataclasses import dataclass
from pathlib import Path
from types import SimpleNamespace

import fetch_webcam_models as fetcher
import webcam_stream as ws
import webcam_tracker as tracker

ROOT = Path(__file__).resolve().parents[2]
FIXTURE_SCRIPT = ROOT / "Assets" / "Tests" / "EditMode" / "Fixtures" / "make_webcam_fixture.py"


def load_fixture_module():
    # Assets/ 안에 __pycache__를 만들지 않는다(Unity가 에셋으로 읽는다)
    saved = sys.dont_write_bytecode
    sys.dont_write_bytecode = True
    try:
        spec = importlib.util.spec_from_file_location("make_webcam_fixture", FIXTURE_SCRIPT)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        return module
    finally:
        sys.dont_write_bytecode = saved


fixture = load_fixture_module()


def body(offset=0.0):
    return [ws.Landmark(i + offset, -i * 0.5, i * 0.25, 0.5, 0.75) for i in range(ws.BODY_LANDMARKS)]


def face_values():
    return [i / 64.0 for i in range(ws.BLENDSHAPES)]


def image_points():
    return [(i / 64.0, 1.0 - i / 32.0) for i in range(ws.BODY_LANDMARKS)]


def full_frame(**overrides):
    values = dict(source_id="webcam", sequence=7, t0_micros=1_234_567_890_123,
                  landmarks=body(), blendshapes=face_values(), face_matrix=ws.IDENTITY)
    values.update(overrides)
    return ws.Frame(**values)


# MediaPipe 결과를 흉내 낸 가짜. 추적기는 속성 이름만 본다.
@dataclass
class FakeLandmark:
    x: float
    y: float
    z: float
    visibility: object = 1.0
    presence: object = 1.0


@dataclass
class FakeCategory:
    category_name: str
    score: float


def fake_pose(points, image=None):
    return SimpleNamespace(pose_landmarks=[image] if image else [], pose_world_landmarks=[points] if points else [])


def fake_face(categories, matrix):
    return SimpleNamespace(face_landmarks=[], face_blendshapes=[categories] if categories is not None else [],
                           facial_transformation_matrixes=[matrix] if matrix is not None else [])


class PacketLayoutTests(unittest.TestCase):
    def test_header_bytes(self):
        data = ws.encode(full_frame())
        self.assertEqual(data[:4], b"VLWC")
        self.assertEqual(data[4], 2)  # 버전
        self.assertEqual(data[5], ws.FLAG_BODY | ws.FLAG_FACE)
        self.assertEqual(data[6], 6)
        self.assertEqual(data[7:13], b"webcam")
        self.assertEqual(struct.unpack_from("<IQ", data, 13), (7, 1_234_567_890_123))
        self.assertEqual(data[25], ws.BODY_LANDMARKS)

    def test_landmarks_follow_count_as_five_floats(self):
        data = ws.encode(full_frame())
        first = struct.unpack_from("<5f", data, 26)
        last = struct.unpack_from("<5f", data, 26 + 32 * 20)
        self.assertEqual(first, (0.0, 0.0, 0.0, 0.5, 0.75))
        self.assertEqual(last, (32.0, -16.0, 8.0, 0.5, 0.75))

    def test_face_section_after_body(self):
        data = ws.encode(full_frame())
        pos = 26 + 33 * 20
        self.assertEqual(data[pos], ws.BLENDSHAPES)
        shapes = struct.unpack_from("<52f", data, pos + 1)
        matrix = struct.unpack_from("<16f", data, pos + 1 + 52 * 4)
        self.assertEqual(list(shapes), face_values())
        self.assertEqual(matrix, ws.IDENTITY)
        self.assertEqual(len(data), pos + 1 + 52 * 4 + 16 * 4)

    def test_image_section_between_body_and_face(self):
        data = ws.encode(full_frame(image=image_points(), image_aspect=16 / 9))
        self.assertEqual(data[5], ws.FLAG_BODY | ws.FLAG_FACE | ws.FLAG_IMAGE)
        pos = 26 + 33 * 20
        self.assertAlmostEqual(struct.unpack_from("<f", data, pos)[0], 16 / 9, places=6)
        self.assertEqual(struct.unpack_from("<2f", data, pos + 4), image_points()[0])
        self.assertEqual(struct.unpack_from("<2f", data, pos + 4 + 32 * 8), image_points()[32])
        self.assertEqual(data[pos + 4 + 33 * 8], ws.BLENDSHAPES)

    def test_full_packet_fits_one_mtu(self):
        self.assertEqual(len(ws.encode(full_frame())), 959)
        data = ws.encode(full_frame(image=image_points(), image_aspect=16 / 9))
        self.assertEqual(len(data), 959 + 4 + 33 * 8)
        self.assertEqual(len(data), ws.max_packet_size())
        self.assertLessEqual(len(data), ws.MTU_BUDGET)
        longest = ws.encode(full_frame(source_id="s" * ws.MAX_SOURCE_ID_BYTES, image=image_points(), image_aspect=1.0))
        self.assertLessEqual(len(longest), ws.MTU_BUDGET)
        self.assertLessEqual(len(longest), 1472)  # 이더넷 MTU 1500 - IP·UDP 머리

    def test_no_face_frame(self):
        data = ws.encode(full_frame(blendshapes=[], face_matrix=()))
        self.assertEqual(data[5], ws.FLAG_BODY)
        self.assertEqual(data[-1], 0)  # 블렌드셰이프 개수
        self.assertEqual(len(data), 26 + 33 * 20 + 1)

    def test_no_body_frame(self):
        data = ws.encode(full_frame(landmarks=[]))
        self.assertEqual(data[5], ws.FLAG_FACE)
        self.assertEqual(data[25], 0)
        self.assertEqual(data[26], ws.BLENDSHAPES)
        self.assertEqual(len(data), 27 + 52 * 4 + 16 * 4)

    def test_no_person_frame(self):
        data = ws.encode(full_frame(landmarks=[], blendshapes=[], face_matrix=()))
        self.assertEqual(data[5], 0)
        self.assertEqual(data[25:], b"\x00\x00")
        self.assertEqual(len(data), 27)

    def test_sequence_wraps_to_u32(self):
        data = ws.encode(full_frame(sequence=2 ** 32 + 5))
        self.assertEqual(struct.unpack_from("<I", data, 13)[0], 5)


class CodecTests(unittest.TestCase):
    def test_round_trip(self):
        for frame in (full_frame(), full_frame(blendshapes=[], face_matrix=()),
                      full_frame(landmarks=[]), full_frame(landmarks=[], blendshapes=[], face_matrix=()),
                      full_frame(image=image_points(), image_aspect=0.5),
                      full_frame(blendshapes=[], face_matrix=(), image=image_points(), image_aspect=2.0)):
            decoded = ws.decode(ws.encode(frame))
            self.assertEqual(decoded, frame)

    def test_encode_rejects_bad_frames(self):
        bad = [
            full_frame(landmarks=body()[:32]),
            full_frame(blendshapes=face_values()[:51]),
            full_frame(face_matrix=()),
            full_frame(blendshapes=[]),
            full_frame(face_matrix=ws.IDENTITY[:15]),
            full_frame(source_id=""),
            full_frame(source_id="s" * 65),
            full_frame(landmarks=[], image=image_points(), image_aspect=1.0),
            full_frame(image=image_points()[:32], image_aspect=1.0),
        ]
        for frame in bad:
            with self.assertRaises(ValueError):
                ws.encode(frame)

    def test_decode_rejects_broken_packets(self):
        good = ws.encode(full_frame())
        no_face = ws.encode(full_frame(blendshapes=[], face_matrix=()))
        with_image = ws.encode(full_frame(image=image_points(), image_aspect=1.0))
        broken = {
            "empty": b"",
            "magic": b"XXXX" + good[4:],
            "version 1": good[:4] + b"\x01" + good[5:],
            "version 3": good[:4] + b"\x03" + good[5:],
            "unknown flag": good[:5] + b"\x0b" + good[6:],
            "flag without image": good[:5] + bytes([ws.FLAG_BODY | ws.FLAG_FACE | ws.FLAG_IMAGE]) + good[6:],
            "image without flag": with_image[:5] + bytes([ws.FLAG_BODY | ws.FLAG_FACE]) + with_image[6:],
            "image without body": with_image[:5] + bytes([ws.FLAG_FACE | ws.FLAG_IMAGE]) + with_image[6:],
            "flag without body": good[:5] + bytes([ws.FLAG_FACE]) + good[6:],
            "flag without face": no_face[:5] + bytes([ws.FLAG_BODY | ws.FLAG_FACE]) + no_face[6:],
            "truncated": good[:-1],
            "trailing": good + b"\x00",
            "source past end": good[:6] + b"\xff" + good[7:],
            "empty source": good[:6] + b"\x00" + good[7:],
        }
        for name, data in broken.items():
            with self.subTest(name), self.assertRaises(ValueError):
                ws.decode(data)

    def test_every_truncation_is_rejected(self):
        for good in (ws.encode(full_frame()), ws.encode(full_frame(image=image_points(), image_aspect=1.0))):
            for length in range(len(good)):
                with self.assertRaises(ValueError):
                    ws.decode(good[:length])

    def test_names(self):
        self.assertEqual(ws.LANDMARK_NAMES[11], "left_shoulder")
        self.assertEqual(ws.LANDMARK_NAMES[32], "right_foot_index")
        self.assertEqual(ws.BLENDSHAPE_NAMES[0], "_neutral")
        self.assertEqual(ws.BLENDSHAPE_NAMES[25], "jawOpen")
        self.assertEqual(ws.BLENDSHAPE_NAMES[51], "noseSneerRight")
        self.assertNotIn("tongueOut", ws.BLENDSHAPE_NAMES)


class ResultTests(unittest.TestCase):
    def test_body_copies_world_landmarks_as_is(self):
        points = [FakeLandmark(i * 0.1, -i * 0.2, i * 0.3, 0.25, 0.5) for i in range(33)]
        landmarks = tracker.body_from_result(fake_pose(points))
        self.assertEqual(len(landmarks), 33)
        self.assertAlmostEqual(landmarks[5].x, 0.5)
        self.assertAlmostEqual(landmarks[5].y, -1.0)
        self.assertAlmostEqual(landmarks[5].z, 1.5)
        self.assertEqual((landmarks[5].visibility, landmarks[5].presence), (0.25, 0.5))

    def test_missing_visibility_is_zero(self):
        points = [FakeLandmark(0.0, 0.0, 0.0, None, None) for _ in range(33)]
        landmarks = tracker.body_from_result(fake_pose(points))
        self.assertEqual((landmarks[0].visibility, landmarks[0].presence), (0.0, 0.0))

    def test_no_person_is_empty(self):
        self.assertEqual(tracker.body_from_result(fake_pose(None)), [])
        self.assertEqual(tracker.body_from_result(SimpleNamespace()), [])
        self.assertEqual(tracker.body_from_result(fake_pose([FakeLandmark(0, 0, 0)] * 5)), [])

    def test_blendshapes_are_placed_by_name(self):
        categories = [
            FakeCategory("jawOpen", 0.5),
            FakeCategory("_neutral", 0.125),
            FakeCategory("eyeBlinkRight", 0.75),
            FakeCategory("tongueOut", 0.9),  # 목록에 없는 이름은 버린다
        ]
        values, _ = tracker.face_from_result(fake_face(categories, [[1, 0, 0, 0]] * 4))
        self.assertEqual(len(values), 52)
        self.assertEqual(values[ws.BLENDSHAPE_NAMES.index("jawOpen")], 0.5)
        self.assertEqual(values[0], 0.125)
        self.assertEqual(values[ws.BLENDSHAPE_NAMES.index("eyeBlinkRight")], 0.75)
        self.assertEqual(sum(1 for v in values if v != 0.0), 3)  # 모델이 내지 않은 이름은 0

    def test_matrix_is_row_major(self):
        matrix = [[r * 4 + c for c in range(4)] for r in range(4)]
        _, flat = tracker.face_from_result(fake_face([FakeCategory("jawOpen", 0.5)], matrix))
        self.assertEqual(flat, tuple(float(i) for i in range(16)))

    def test_face_needs_blendshapes_and_matrix(self):
        self.assertEqual(tracker.face_from_result(fake_face(None, None)), ([], ()))
        self.assertEqual(tracker.face_from_result(fake_face([FakeCategory("jawOpen", 1.0)], None)), ([], ()))
        self.assertEqual(tracker.face_from_result(fake_face(None, [[0] * 4] * 4)), ([], ()))
        self.assertEqual(tracker.face_from_result(SimpleNamespace()), ([], ()))

    def test_image_copies_normalized_points_and_aspect(self):
        world = [FakeLandmark(0.0, 0.0, 0.0) for _ in range(33)]
        image = [FakeLandmark(i / 40.0, 1 - i / 40.0, 0.5) for i in range(33)]
        points, aspect = tracker.image_from_result(fake_pose(world, image), 1280, 720)
        self.assertEqual(len(points), 33)
        self.assertEqual(points[8], (0.2, 0.8))
        self.assertAlmostEqual(aspect, 16 / 9)

    def test_no_image_without_points_or_size(self):
        world = [FakeLandmark(0.0, 0.0, 0.0) for _ in range(33)]
        image = [FakeLandmark(0.5, 0.5, 0.0) for _ in range(33)]
        self.assertEqual(tracker.image_from_result(fake_pose(world), 640, 360), ([], 0.0))
        self.assertEqual(tracker.image_from_result(fake_pose(world, image[:5]), 640, 360), ([], 0.0))
        self.assertEqual(tracker.image_from_result(fake_pose(world, image), 0, 0), ([], 0.0))

    def test_build_frame_sends_image_with_body_only(self):
        world = [FakeLandmark(0.1, 0.2, 0.3) for _ in range(33)]
        image = [FakeLandmark(0.25, 0.75, 0.0) for _ in range(33)]
        decoded = ws.decode(ws.encode(tracker.build_frame("webcam", 1, 2, fake_pose(world, image), fake_face(None, None),
                                                          640, 480)))
        self.assertTrue(decoded.has_image)
        self.assertEqual(decoded.image[0], (0.25, 0.75))
        self.assertAlmostEqual(decoded.image_aspect, 4 / 3, places=6)
        no_body = tracker.build_frame("webcam", 1, 2, fake_pose(None, image), fake_face(None, None), 640, 480)
        self.assertFalse(no_body.has_image)

    def test_build_frame_encodes_both_absent(self):
        frame = tracker.build_frame("webcam", 3, 99, fake_pose(None), fake_face(None, None))
        data = ws.encode(frame)
        self.assertEqual(data[5], 0)
        self.assertEqual(ws.decode(data).sequence, 3)

    def test_build_frame_encodes_real_shaped_result(self):
        points = [FakeLandmark(0.1, 0.2, 0.3, 0.9, 0.95) for _ in range(33)]
        categories = [FakeCategory(name, 0.5) for name in ws.BLENDSHAPE_NAMES]
        frame = tracker.build_frame("webcam", 1, 2, fake_pose(points),
                                    fake_face(categories, [[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1]]))
        decoded = ws.decode(ws.encode(frame))
        self.assertTrue(decoded.has_body and decoded.has_face)
        self.assertEqual(decoded.blendshapes, [0.5] * 52)
        self.assertEqual(decoded.face_matrix, ws.IDENTITY)


class StatsTests(unittest.TestCase):
    def test_line_every_second(self):
        out = io.StringIO()
        stats = tracker.Stats(start=10.0, out=out)
        stats.add(True, True, 0.020, (True, True))
        stats.add(False, True, 0.030, (True, False))
        stats.add(True, False, 0.010, (True, True))  # 몸이 없는 프레임은 팔 비율에 들지 않는다
        stats.add(True, True, 0.020, (False, False))
        self.assertIsNone(stats.tick(10.5))
        line = stats.tick(11.0)
        self.assertEqual(line, "frames 4  face 75%  body 75%  arms in L 67% R 33%  capture->send avg 20.0 ms max 30.0 ms")
        self.assertEqual(out.getvalue(), line + "\n")
        self.assertEqual(stats.frames, 0)
        self.assertIsNone(stats.tick(11.5))

    def test_empty_window(self):
        stats = tracker.Stats(start=0.0, out=io.StringIO())
        self.assertEqual(stats.tick(1.0), "frames 0  face -  body -  arms in -  capture->send -")

    def test_no_body_window_has_no_arm_rate(self):
        stats = tracker.Stats(start=0.0, out=io.StringIO())
        stats.add(True, False, 0.010)
        self.assertEqual(stats.tick(1.0), "frames 1  face 100%  body 0%  arms in -  capture->send avg 10.0 ms max 10.0 ms")

    def test_arms_in_frame_uses_elbow_and_wrist_presence(self):
        def body(left_wrist_presence, right_elbow_presence):
            points = [ws.Landmark(0.0, 0.0, 0.0, 0.9, 0.9) for _ in range(ws.BODY_LANDMARKS)]
            points[ws.LANDMARK_NAMES.index("left_wrist")] = ws.Landmark(0.0, 0.0, 0.0, 0.9, left_wrist_presence)
            points[ws.LANDMARK_NAMES.index("right_elbow")] = ws.Landmark(0.0, 0.0, 0.0, 0.9, right_elbow_presence)
            return points
        self.assertEqual(tracker.arms_in_frame(body(0.5, 0.9)), (True, True))
        self.assertEqual(tracker.arms_in_frame(body(0.05, 0.49)), (False, False))
        self.assertEqual(tracker.arms_in_frame([]), (False, False))

    def test_video_clock_is_strictly_increasing(self):
        clock = tracker.VideoClock()
        self.assertEqual([clock.next(m) for m in (0, 0, 0.4, 5, 3, 33.3)], [0, 1, 2, 5, 6, 33])


class CommandLineTests(unittest.TestCase):
    def test_import_does_not_need_mediapipe(self):
        self.assertNotIn("mediapipe", sys.modules)
        self.assertNotIn("cv2", sys.modules)

    def test_defaults(self):
        args = tracker.parse_args([])
        self.assertEqual((args.camera, args.video, args.host, args.port, args.source_id),
                         (0, None, "127.0.0.1", 39700, "webcam"))

    def test_no_fault_or_control_options(self):
        for option in (["--control-port", "39601"], ["--dropout", "0.1:1"], ["--occlusion", "left-arm"],
                       ["--jitter", "all:3"]):
            with self.assertRaises(SystemExit), redirect_stdout(io.StringIO()), \
                    mock.patch("sys.stderr", io.StringIO()):
                tracker.parse_args(option)

    def test_camera_and_video_are_exclusive(self):
        with self.assertRaises(SystemExit), mock.patch("sys.stderr", io.StringIO()):
            tracker.parse_args(["--camera", "1", "--video", "a.mp4"])

    def test_loop_needs_a_video(self):
        self.assertTrue(tracker.parse_args(["--video", "a.mp4", "--loop"]).loop)
        self.assertFalse(tracker.parse_args(["--video", "a.mp4"]).loop)
        with self.assertRaises(SystemExit), mock.patch("sys.stderr", io.StringIO()):
            tracker.parse_args(["--loop"])

    def test_read_frame_rewinds_only_when_looping(self):
        class Capture:
            def __init__(self, frames):
                self.frames = list(frames)
                self.position = 0

            def read(self):
                if self.position < len(self.frames):
                    self.position += 1
                    return True, self.frames[self.position - 1]
                return False, None

            def rewind(self):
                self.position = 0

        capture = Capture(["a", "b"])
        got = [tracker.read_frame(capture, True, capture.rewind)[1] for _ in range(5)]
        self.assertEqual(got, ["a", "b", "a", "b", "a"])
        capture = Capture(["a"])
        self.assertEqual([tracker.read_frame(capture, False, capture.rewind)[0] for _ in range(2)], [True, False])
        empty = Capture([])
        self.assertFalse(tracker.read_frame(empty, True, empty.rewind)[0])  # 빈 영상은 되풀이해도 끝

    def test_missing_models_stop_before_mediapipe(self):
        with tempfile.TemporaryDirectory() as tmp, mock.patch("sys.stderr", io.StringIO()) as err:
            code = tracker.main(["--models-dir", tmp])
        self.assertEqual(code, tracker.EXIT_SETUP)
        self.assertIn("fetch_webcam_models.py", err.getvalue())
        self.assertNotIn("mediapipe", sys.modules)


class FetchTests(unittest.TestCase):
    def model_for(self, data):
        md5 = base64.b64encode(hashlib.md5(data).digest()).decode("ascii")
        sha = hashlib.sha256(data).hexdigest()
        return fetcher.Model("m.task", "https://example.invalid/m.task", len(data), md5, sha)

    def fake_retrieve(self, data):
        def retrieve(url, path):
            Path(path).write_bytes(data)
        return retrieve

    def test_official_versioned_urls(self):
        for model in fetcher.MODELS:
            self.assertTrue(model.url.startswith("https://storage.googleapis.com/mediapipe-models/"))
            self.assertIn("/float16/1/", model.url)
            self.assertTrue(model.url.endswith("/" + model.name))
            self.assertGreater(model.size, 0)
            self.assertRegex(model.sha256, r"^[0-9a-f]{64}$")
        self.assertEqual(fetcher.FACE.sha256, "64184e229b263107bc2b804c6625db1341ff2bb731874b0bcc2fe6544e0bc9ff")
        self.assertEqual(fetcher.POSE.sha256, "5134a3aad27a58b93da0088d431f366da362b44e3ccfbe3462b3827a839011b1")

    def test_models_dir_is_ignored(self):
        self.assertIn("/Tools/webcam/models/", (ROOT / ".gitignore").read_text(encoding="utf-8").splitlines())

    def test_good_download_is_kept(self):
        data = b"model bytes"
        model = self.model_for(data)
        with tempfile.TemporaryDirectory() as tmp, redirect_stdout(io.StringIO()):
            self.assertTrue(fetcher.fetch(model, Path(tmp), self.fake_retrieve(data)))
            self.assertEqual((Path(tmp) / "m.task").read_bytes(), data)
            # 다시 부르면 받지 않는다
            self.assertTrue(fetcher.fetch(model, Path(tmp), retrieve=None))

    def test_bad_download_is_removed(self):
        model = self.model_for(b"model bytes")
        for wrong in (b"model bytez", b"short"):
            with tempfile.TemporaryDirectory() as tmp, redirect_stdout(io.StringIO()), \
                    mock.patch("sys.stderr", io.StringIO()):
                self.assertFalse(fetcher.fetch(model, Path(tmp), self.fake_retrieve(wrong)))
                self.assertEqual(list(Path(tmp).iterdir()), [])

    def test_pinned_sha256_mismatch_is_rejected(self):
        data = b"model bytes"
        model = self.model_for(data)
        wrong = fetcher.Model(model.name, model.url, model.size, model.md5, "0" * 64)
        with tempfile.TemporaryDirectory() as tmp, redirect_stdout(io.StringIO()), \
                mock.patch("sys.stderr", io.StringIO()):
            self.assertFalse(fetcher.fetch(wrong, Path(tmp), self.fake_retrieve(data)))

    def test_sha256_is_checked_even_when_size_and_md5_match(self):
        data = b"model bytes"
        model = self.model_for(data)
        other = fetcher.Model(model.name, model.url, model.size, model.md5, hashlib.sha256(b"other").hexdigest())
        with tempfile.TemporaryDirectory() as tmp, redirect_stdout(io.StringIO()), \
                mock.patch("sys.stderr", io.StringIO()) as err:
            self.assertFalse(fetcher.fetch(other, Path(tmp), self.fake_retrieve(data)))
            self.assertEqual(list(Path(tmp).iterdir()), [])
        self.assertIn("sha256", err.getvalue())

    def test_stale_file_is_fetched_again(self):
        data = b"model bytes"
        model = self.model_for(data)
        with tempfile.TemporaryDirectory() as tmp, redirect_stdout(io.StringIO()):
            (Path(tmp) / model.name).write_bytes(b"old model")
            self.assertTrue(fetcher.fetch(model, Path(tmp), self.fake_retrieve(data)))
            self.assertEqual((Path(tmp) / model.name).read_bytes(), data)


class FixtureTests(unittest.TestCase):
    def test_committed_fixture_matches_script_output(self):
        # 다르면 python3 Assets/Tests/EditMode/Fixtures/make_webcam_fixture.py 로 다시 만든다.
        for name, data in fixture.build().items():
            with self.subTest(name):
                self.assertEqual((fixture.FIXTURE_DIR / name).read_bytes(), data)

    def test_fixture_flags(self):
        files = {name: ws.decode(data) for name, data in fixture.build().items()}
        expected = {
            fixture.TPOSE_FILE: (True, True),
            fixture.LEFT_ARM_UP_FILE: (True, True),
            fixture.NO_FACE_FILE: (True, False),
            fixture.NO_PERSON_FILE: (False, False),
        }
        for name, (has_body, has_face) in expected.items():
            self.assertEqual((files[name].has_body, files[name].has_face), (has_body, has_face), name)
        self.assertEqual(files[fixture.TPOSE_FILE].face_matrix, ws.IDENTITY)

    def test_values_survive_float32(self):
        frame = ws.decode(fixture.build()[fixture.TPOSE_FILE])
        for name, point in zip(ws.LANDMARK_NAMES, frame.landmarks):
            self.assertEqual((point.x, point.y, point.z), fixture.TPOSE[name], name)
        for name, value in zip(ws.BLENDSHAPE_NAMES, frame.blendshapes):
            self.assertEqual(value, fixture.FACE_VALUES.get(name, 0.0), name)

    def test_tpose_arms_are_horizontal_and_symmetric(self):
        p = fixture.TPOSE
        for side, sign in (("left", 1), ("right", -1)):
            chain = [p[f"{side}_{j}"] for j in ("shoulder", "elbow", "wrist")]
            self.assertTrue(all(y == -0.5 and z == 0.0 for _, y, z in chain))
            self.assertTrue(all(sign * x > 0 for x, _, _ in chain))
        for name, (x, y, z) in p.items():
            mirror = name.replace("left", "@").replace("right", "left").replace("@", "right")
            self.assertEqual(p[mirror], (-x, y, z), name)

    def test_left_arm_up_changes_only_left_arm(self):
        changed = {n for n in ws.LANDMARK_NAMES if fixture.TPOSE[n] != fixture.LEFT_ARM_UP[n]}
        self.assertEqual(changed, {"left_elbow", "left_wrist", "left_pinky", "left_index", "left_thumb"})
        shoulder = fixture.LEFT_ARM_UP["left_shoulder"]
        for name in changed:
            x, y, _ = fixture.LEFT_ARM_UP[name]
            self.assertEqual(x, shoulder[0])
            self.assertLess(y, shoulder[1])  # 위(y가 작다)

    def test_arm_segment_lengths_are_kept(self):
        def length(a, b):
            return sum((u - v) ** 2 for u, v in zip(a, b)) ** 0.5
        for a, b in (("shoulder", "elbow"), ("elbow", "wrist"), ("wrist", "index"), ("wrist", "pinky")):
            self.assertAlmostEqual(length(fixture.TPOSE[f"left_{a}"], fixture.TPOSE[f"left_{b}"]),
                                   length(fixture.LEFT_ARM_UP[f"left_{a}"], fixture.LEFT_ARM_UP[f"left_{b}"]))

    def test_fixture_script_lives_with_fixtures(self):
        self.assertEqual(fixture.FIXTURE_DIR, FIXTURE_SCRIPT.parent)
        self.assertFalse((FIXTURE_SCRIPT.parent / "__pycache__").exists())


if __name__ == "__main__":
    unittest.main()
