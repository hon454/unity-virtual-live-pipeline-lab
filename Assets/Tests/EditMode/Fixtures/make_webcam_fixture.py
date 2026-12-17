"""웹캠 어댑터(이슈 #168)의 확인용 합성 webcam stream 패킷을 이 폴더에 만든다.

카메라, 사람 얼굴, 녹화 클립 없이 손으로 정한 값만 쓴다. 좌표는 MediaPipe Pose Landmarker의 세계 좌표 그대로다:
미터, 두 엉덩이 가운데 원점, x는 화면 오른쪽, y는 아래, z는 화면 안쪽(작을수록 카메라에 가깝다). 사람은 카메라를
보고 서 있어서 그 사람의 왼쪽(left_*)이 화면 오른쪽(x > 0)이다. 값은 float32로 정확히 나타나는 수만 쓴다.

- webcam_tpose.bytes: T자세 몸(두 팔을 옆으로 수평, 손바닥 아래) + 얼굴(정한 블렌드셰이프, 단위 행렬)
- webcam_left_arm_up.bytes: T자세에서 왼팔(left_shoulder 위로 팔꿈치, 손목, 손 점)만 곧게 위로 든 몸 + 같은 얼굴
- webcam_no_face.bytes: T자세 몸만, 얼굴 없음
- webcam_no_person.bytes: 몸도 얼굴도 없음

visibility는 0.875, presence는 0.9375(모든 점). 블렌드셰이프는 FACE_VALUES 말고 모두 0이다.
Python 단위 테스트(Tools/tests/test_webcam_tracker.py)가 지금 만드는 바이트와 커밋된 파일이 같은지 확인한다.
형식이나 값을 바꾸면 다시 만든다.

    python3 Assets/Tests/EditMode/Fixtures/make_webcam_fixture.py
"""

import sys
from pathlib import Path

FIXTURE_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(FIXTURE_DIR.parents[3] / "Tools"))

import webcam_stream as ws  # noqa: E402

TPOSE_FILE = "webcam_tpose.bytes"
LEFT_ARM_UP_FILE = "webcam_left_arm_up.bytes"
NO_FACE_FILE = "webcam_no_face.bytes"
NO_PERSON_FILE = "webcam_no_person.bytes"

SOURCE_ID = ws.DEFAULT_SOURCE_ID
T0_MICROS = 1_765_000_000_123_456
VISIBILITY = 0.875
PRESENCE = 0.9375

# T자세 점(x, y, z). 어깨 높이 y = -0.5, 팔은 어깨에서 x 방향으로 곧게 뻗는다.
TPOSE = {
    "nose": (0.0, -0.75, -0.125),
    "left_eye_inner": (0.015625, -0.78125, -0.109375),
    "left_eye": (0.03125, -0.78125, -0.109375),
    "left_eye_outer": (0.046875, -0.78125, -0.09375),
    "right_eye_inner": (-0.015625, -0.78125, -0.109375),
    "right_eye": (-0.03125, -0.78125, -0.109375),
    "right_eye_outer": (-0.046875, -0.78125, -0.09375),
    "left_ear": (0.078125, -0.765625, -0.015625),
    "right_ear": (-0.078125, -0.765625, -0.015625),
    "mouth_left": (0.03125, -0.6875, -0.109375),
    "mouth_right": (-0.03125, -0.6875, -0.109375),
    "left_shoulder": (0.1875, -0.5, 0.0),
    "right_shoulder": (-0.1875, -0.5, 0.0),
    "left_elbow": (0.46875, -0.5, 0.0),
    "right_elbow": (-0.46875, -0.5, 0.0),
    "left_wrist": (0.71875, -0.5, 0.0),
    "right_wrist": (-0.71875, -0.5, 0.0),
    # 손바닥이 아래라 검지가 앞(카메라 쪽, z < 0), 새끼가 뒤다
    "left_pinky": (0.8125, -0.5, 0.03125),
    "right_pinky": (-0.8125, -0.5, 0.03125),
    "left_index": (0.8125, -0.5, -0.03125),
    "right_index": (-0.8125, -0.5, -0.03125),
    "left_thumb": (0.765625, -0.5, -0.0625),
    "right_thumb": (-0.765625, -0.5, -0.0625),
    "left_hip": (0.09375, 0.0, 0.0),
    "right_hip": (-0.09375, 0.0, 0.0),
    "left_knee": (0.09375, 0.4375, 0.0),
    "right_knee": (-0.09375, 0.4375, 0.0),
    "left_ankle": (0.09375, 0.875, 0.0),
    "right_ankle": (-0.09375, 0.875, 0.0),
    "left_heel": (0.09375, 0.90625, 0.0625),
    "right_heel": (-0.09375, 0.90625, 0.0625),
    "left_foot_index": (0.09375, 0.9375, -0.125),
    "right_foot_index": (-0.09375, 0.9375, -0.125),
}

# 왼팔을 곧게 위로(y가 작을수록 위). 팔 길이와 손 모양은 T자세와 같고, 손바닥은 몸 바깥(x +)을 본다.
LEFT_ARM_UP = dict(TPOSE)
LEFT_ARM_UP.update({
    "left_elbow": (0.1875, -0.78125, 0.0),
    "left_wrist": (0.1875, -1.03125, 0.0),
    "left_pinky": (0.1875, -1.125, 0.03125),
    "left_index": (0.1875, -1.125, -0.03125),
    "left_thumb": (0.1875, -1.078125, -0.0625),
})

# 정한 블렌드셰이프 값. 나머지는 0
FACE_VALUES = {
    "_neutral": 0.125,
    "eyeBlinkLeft": 0.25,
    "eyeLookOutRight": 0.375,
    "jawOpen": 0.5,
    "mouthSmileLeft": 0.75,
    "mouthSmileRight": 0.625,
}

assert set(TPOSE) == set(ws.LANDMARK_NAMES)
assert set(FACE_VALUES) <= set(ws.BLENDSHAPE_NAMES)


def landmarks(points):
    return [ws.Landmark(*points[name], VISIBILITY, PRESENCE) for name in ws.LANDMARK_NAMES]


def blendshapes():
    return [FACE_VALUES.get(name, 0.0) for name in ws.BLENDSHAPE_NAMES]


def frame(sequence, points=None, face=True):
    return ws.Frame(
        source_id=SOURCE_ID,
        sequence=sequence,
        t0_micros=T0_MICROS + sequence * 33_333,
        landmarks=landmarks(points) if points else [],
        blendshapes=blendshapes() if face else [],
        face_matrix=ws.IDENTITY if face else (),
    )


def build():
    return {
        TPOSE_FILE: ws.encode(frame(1, TPOSE)),
        LEFT_ARM_UP_FILE: ws.encode(frame(2, LEFT_ARM_UP)),
        NO_FACE_FILE: ws.encode(frame(3, TPOSE, face=False)),
        NO_PERSON_FILE: ws.encode(frame(4, None, face=False)),
    }


def main():
    for name, data in build().items():
        (FIXTURE_DIR / name).write_bytes(data)
        print(f"wrote {FIXTURE_DIR / name} ({len(data)} bytes)")


if __name__ == "__main__":
    main()
