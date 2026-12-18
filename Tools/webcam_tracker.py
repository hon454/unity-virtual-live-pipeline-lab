"""웹캠 영상에서 MediaPipe로 얼굴과 상체를 잡아 webcam stream 패킷(webcam_stream.py)으로 UDP에 보낸다.

카메라(기본 0번)나 --video FILE에서 프레임을 읽고, 프레임마다 Face Landmarker와 Pose Landmarker를 CPU
위임으로 돌려(VIDEO 모드) 패킷 하나를 보낸다(기본 127.0.0.1:39700). MediaPipe가 낸 값을 그대로 담고 매핑과
좌표계 변환은 하지 않는다(ADR-0001 결정 1). 영상은 뒤집지 않는다. 블렌드셰이프의 Left/Right와 몸 점의
left/right는 화면 속 사람 기준이다. 사람이나 얼굴이 없는 프레임도 보내고 표시 비트로 알린다.

웹캠은 실제 입력이라 결함 옵션과 --control-port가 없다(이슈 #20 결정 1 근거). 1초마다 표준 출력에 그동안
받은 프레임 수, 얼굴·몸을 잡은 비율, 몸을 잡은 프레임 중 두 팔이 화면 안이었던 비율, 캡처→보냄 시간(평균·최대)을
한 줄로 찍는다. 캡처 시각은 카메라에서
프레임 읽기가 끝난 때이고 패킷의 t0(벽시계 마이크로초)도 그때 잰다.

의존 패키지(MediaPipe, OpenCV)는 추적기 전용 가상 환경에 둔다(이슈 #21 결정 5 "가"). 나머지 Tools/는
표준 라이브러리만 쓰고, 이 파일도 MediaPipe와 OpenCV를 run() 안에서만 불러와 테스트가 그 둘 없이 돈다.

    python3 -m venv Tools/webcam/.venv
    Tools/webcam/.venv/bin/pip install -r Tools/webcam/requirements.txt
    python3 Tools/fetch_webcam_models.py
    Tools/webcam/.venv/bin/python Tools/webcam_tracker.py              # 카메라 0번
    Tools/webcam/.venv/bin/python Tools/webcam_tracker.py --video clip.mp4
    Tools/webcam/.venv/bin/python Tools/webcam_tracker.py --video clip.mp4 --loop   # 끝나면 처음부터 다시(이슈 #259)

카메라나 모델, 패키지가 없으면 이유를 한 줄 찍고 2로 끝난다.
"""

import argparse
import socket
import sys
import time
from pathlib import Path

import webcam_stream as ws
from fetch_webcam_models import DEST as MODELS_DIR
from fetch_webcam_models import FACE, POSE

EXIT_SETUP = 2  # 카메라, 모델, 패키지가 없어 시작하지 못함

_BLENDSHAPE_INDEX = {name: i for i, name in enumerate(ws.BLENDSHAPE_NAMES)}


def body_from_result(pose_result):
    """Pose Landmarker 결과의 첫 사람 세계 좌표 33개. 사람이 없으면 빈 목록."""
    people = getattr(pose_result, "pose_world_landmarks", None) or []
    if not people or len(people[0]) != ws.BODY_LANDMARKS:
        return []
    return [
        ws.Landmark(
            ws.number(p.x, float("nan")),
            ws.number(p.y, float("nan")),
            ws.number(p.z, float("nan")),
            ws.number(p.visibility, 0.0),
            ws.number(p.presence, 0.0),
        )
        for p in people[0]
    ]


def image_from_result(pose_result, width, height):
    """같은 사람의 이미지 좌표 33개((x, y), 0~1)와 가로세로비. 사람이 없거나 크기를 모르면 ([], 0.0).

    어댑터가 팔의 화면 안 방향을 여기서 받는다(#233): 세계 좌표는 이미지보다 팔을 화면 안에서 틀어 놓는다.
    """
    people = getattr(pose_result, "pose_landmarks", None) or []
    if not people or len(people[0]) != ws.BODY_LANDMARKS or not width or not height:
        return [], 0.0
    points = [(ws.number(p.x, float("nan")), ws.number(p.y, float("nan"))) for p in people[0]]
    return points, width / height


# 팔이 화면 안이라고 볼 presence(팔꿈치·손목 중 작은 값). 어댑터의 WebcamFrameConverter.ArmOutOfFramePresence와 같다
ARM_IN_FRAME_PRESENCE = 0.5
_ARM_POINTS = {
    side: (ws.LANDMARK_NAMES.index(f"{side}_elbow"), ws.LANDMARK_NAMES.index(f"{side}_wrist"))
    for side in ("left", "right")
}


def arms_in_frame(landmarks):
    """사람 자신의 (왼팔, 오른팔)이 화면 안인지. 팔꿈치와 손목의 presence가 모두 문턱 이상이면 안이다."""
    if not landmarks:
        return (False, False)
    return tuple(
        min(landmarks[e].presence, landmarks[w].presence) >= ARM_IN_FRAME_PRESENCE
        for e, w in (_ARM_POINTS["left"], _ARM_POINTS["right"])
    )


def face_from_result(face_result):
    """Face Landmarker 결과의 첫 얼굴 (블렌드셰이프 52개, 행렬 16개). 얼굴이 없으면 ([], ()).

    블렌드셰이프는 모델이 낸 이름으로 BLENDSHAPE_NAMES의 자리를 찾는다. 목록에 없는 이름은 버리고, 모델이
    내지 않은 이름은 0이다. 블렌드셰이프나 변환 행렬 중 하나라도 없으면 얼굴이 없는 것으로 본다.
    """
    shapes = getattr(face_result, "face_blendshapes", None) or []
    matrices = getattr(face_result, "facial_transformation_matrixes", None) or []
    if not shapes or len(matrices) == 0:
        return [], ()
    values = [0.0] * ws.BLENDSHAPES
    for category in shapes[0]:
        index = _BLENDSHAPE_INDEX.get(category.category_name)
        if index is not None:
            values[index] = ws.number(category.score, 0.0)
    m = matrices[0]
    matrix = tuple(float(m[r][c]) for r in range(4) for c in range(4))
    return values, matrix


def build_frame(source_id, sequence, t0_micros, pose_result, face_result, width=0, height=0):
    """한 프레임의 패킷 내용. width·height(픽셀)를 주면 몸 점의 이미지 좌표도 싣는다."""
    blendshapes, matrix = face_from_result(face_result)
    landmarks = body_from_result(pose_result)
    image, aspect = image_from_result(pose_result, width, height) if landmarks else ([], 0.0)
    return ws.Frame(
        source_id=source_id,
        sequence=sequence,
        t0_micros=t0_micros,
        landmarks=landmarks,
        blendshapes=blendshapes,
        face_matrix=matrix,
        image=image,
        image_aspect=aspect,
    )


class Stats:
    """1초마다 한 줄: 받은 프레임 수, 얼굴·몸 비율, 몸을 잡은 프레임 중 팔이 화면 안인 비율(사람 자신의 왼팔·오른팔),
    캡처→보냄 시간(평균·최대)."""

    def __init__(self, start, interval=1.0, out=None):
        self.interval = interval
        self.out = out or sys.stdout
        self._window_start = start
        self._reset()

    def _reset(self):
        self.frames = 0
        self.faces = 0
        self.bodies = 0
        self.left_arm = 0
        self.right_arm = 0
        self.latency_sum = 0.0
        self.latency_max = 0.0

    def add(self, has_face, has_body, latency_seconds, arms=(False, False)):
        self.frames += 1
        self.faces += bool(has_face)
        self.bodies += bool(has_body)
        if has_body:
            self.left_arm += bool(arms[0])
            self.right_arm += bool(arms[1])
        self.latency_sum += latency_seconds
        self.latency_max = max(self.latency_max, latency_seconds)

    def line(self):
        if self.frames == 0:
            return "frames 0  face -  body -  arms in -  capture->send -"
        face = 100.0 * self.faces / self.frames
        body = 100.0 * self.bodies / self.frames
        if self.bodies:
            arms = f"L {100.0 * self.left_arm / self.bodies:.0f}% R {100.0 * self.right_arm / self.bodies:.0f}%"
        else:
            arms = "-"
        avg = 1000.0 * self.latency_sum / self.frames
        peak = 1000.0 * self.latency_max
        return (f"frames {self.frames}  face {face:.0f}%  body {body:.0f}%  arms in {arms}  "
                f"capture->send avg {avg:.1f} ms max {peak:.1f} ms")

    def tick(self, now):
        """창이 지났으면 한 줄 찍고 비운다. 찍은 줄을 돌려준다."""
        if now - self._window_start < self.interval:
            return None
        text = self.line()
        print(text, file=self.out, flush=True)
        self._reset()
        self._window_start = now
        return text


class VideoClock:
    """detect_for_video에 줄 밀리초 시각. 늘 앞 값보다 크다(MediaPipe VIDEO 모드의 요구)."""

    def __init__(self):
        self._last = -1

    def next(self, millis):
        value = max(int(millis), self._last + 1)
        self._last = value
        return value


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--camera", type=int, default=0, help="카메라 번호(기본 0)")
    source.add_argument("--video", type=Path, help="카메라 대신 읽을 영상 파일. 파일의 fps로 보낸다")
    parser.add_argument("--loop", action="store_true",
                        help="--video가 끝나면 처음부터 다시 읽는다(시연 녹화에서 카메라 대신, 이슈 #259)")
    parser.add_argument("--host", default="127.0.0.1", help="받는 주소(기본 127.0.0.1)")
    parser.add_argument("--port", type=int, default=ws.DEFAULT_PORT, help=f"받는 포트(기본 {ws.DEFAULT_PORT})")
    parser.add_argument("--source-id", default=ws.DEFAULT_SOURCE_ID, help=f"소스 ID(기본 {ws.DEFAULT_SOURCE_ID})")
    parser.add_argument("--models-dir", type=Path, default=MODELS_DIR, help="모델 폴더(기본 Tools/webcam/models)")
    parser.add_argument("--duration", type=float, default=0.0, help="이 초만큼 돌고 끝낸다(0이면 Ctrl+C까지)")
    args = parser.parse_args(argv)
    if args.loop and args.video is None:
        parser.error("--loop은 --video와 함께 준다")
    return args


def read_frame(capture, loop, rewind):
    """프레임 하나를 읽는다. loop이면 끝에서 rewind()로 처음으로 돌아가 한 번 더 읽는다(빈 영상은 끝)."""
    ok, frame = capture.read()
    if not ok and loop:
        rewind()
        ok, frame = capture.read()
    return ok, frame


def fail(message):
    print(f"webcam_tracker: {message}", file=sys.stderr, flush=True)
    return EXIT_SETUP


def run(args):
    for model in (FACE, POSE):
        if not (args.models_dir / model.name).is_file():
            return fail(f"모델 {args.models_dir / model.name}이 없다. python3 Tools/fetch_webcam_models.py로 받는다")
    try:
        import cv2
        from mediapipe.tasks.python import BaseOptions, vision
        from mediapipe.tasks.python.vision.core.image import Image, ImageFormat
    except ImportError as error:
        return fail(f"MediaPipe나 OpenCV를 불러올 수 없다({error}). "
                    "Tools/webcam/requirements.txt로 만든 가상 환경의 python으로 띄운다")

    capture = cv2.VideoCapture(str(args.video) if args.video else args.camera)
    if not capture.isOpened():
        what = f"영상 {args.video}" if args.video else f"카메라 {args.camera}번"
        return fail(f"{what}을 열 수 없다(없거나 카메라 권한이 없다)")
    fps = capture.get(cv2.CAP_PROP_FPS) if args.video else 0.0
    if args.video and not fps > 0:
        fps = 30.0

    def options(model):
        return BaseOptions(model_asset_path=str(args.models_dir / model.name),
                           delegate=BaseOptions.Delegate.CPU)

    face = vision.FaceLandmarker.create_from_options(vision.FaceLandmarkerOptions(
        base_options=options(FACE),
        running_mode=vision.RunningMode.VIDEO,
        num_faces=1,
        output_face_blendshapes=True,
        output_facial_transformation_matrixes=True,
    ))
    pose = vision.PoseLandmarker.create_from_options(vision.PoseLandmarkerOptions(
        base_options=options(POSE),
        running_mode=vision.RunningMode.VIDEO,
        num_poses=1,
    ))
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    address = (args.host, args.port)
    source = f"video {args.video} at {fps:.2f} fps" if args.video else f"camera {args.camera}"
    print(f"webcam_tracker: {source} -> udp {args.host}:{args.port} source '{args.source_id}'", flush=True)

    start = time.perf_counter()
    stats = Stats(start)
    clock = VideoClock()
    sequence = 0
    code = 0
    try:
        while True:
            ok, bgr = read_frame(capture, args.loop, lambda: capture.set(cv2.CAP_PROP_POS_FRAMES, 0))
            captured = time.perf_counter()
            t0 = time.time_ns() // 1000
            if not ok:
                if not args.video:
                    code = fail(f"카메라 {args.camera}번에서 프레임을 읽지 못했다(연결이 끊기거나 권한이 없다)")
                break
            millis = sequence * 1000.0 / fps if args.video else (captured - start) * 1000.0
            stamp = clock.next(millis)
            image = Image(ImageFormat.SRGB, cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
            frame = build_frame(args.source_id, sequence, t0,
                                pose.detect_for_video(image, stamp),
                                face.detect_for_video(image, stamp), bgr.shape[1], bgr.shape[0])
            sock.sendto(ws.encode(frame), address)
            sent = time.perf_counter()
            stats.add(frame.has_face, frame.has_body, sent - captured, arms_in_frame(frame.landmarks))
            stats.tick(sent)
            sequence += 1
            if args.duration > 0 and sent - start >= args.duration:
                break
            if args.video:
                # 영상은 파일의 fps로 흘린다. 추론이 더 느리면 기다리지 않는다
                delay = start + sequence / fps - time.perf_counter()
                if delay > 0:
                    time.sleep(delay)
    except KeyboardInterrupt:
        pass
    finally:
        capture.release()
        face.close()
        pose.close()
        sock.close()
    return code


def main(argv=None):
    return run(parse_args(argv))


if __name__ == "__main__":
    sys.exit(main())
