"""webcam stream UDP 패킷(버전 1)을 만들고 읽는다.

웹캠 추적기(webcam_tracker.py)가 MediaPipe의 결과를 자기 형식 그대로 담아 보내는 패킷이다. 매핑과 좌표계
변환은 하지 않는다(ADR-0001 결정 1). 바이트 배치는 Docs/ARCHITECTURE.md "UDP 패킷"의 "webcam stream"을
따른다. 이 모듈은 표준 라이브러리만 쓴다. 테스트와 고정값 스크립트가 MediaPipe 없이 쓰기 위해서다.

- 모든 값은 리틀 엔디언, 문자열은 길이 1바이트 + UTF-8이다.
- 몸 점은 Pose Landmarker의 세계 좌표 33개(미터, 두 엉덩이 가운데 원점)와 점마다 visibility, presence다.
- 얼굴은 Face Landmarker의 블렌드셰이프 52개(아래 BLENDSHAPE_NAMES 순서)와 얼굴 변환 행렬 4×4(행 우선)다.
- 사람이나 얼굴이 없는 프레임도 보낸다. 없는 쪽은 표시 비트가 꺼지고 개수가 0이며 값이 없다.
"""

import struct
from dataclasses import dataclass, field

MAGIC = b"VLWC"
VERSION = 1
FLAG_BODY = 0x01
FLAG_FACE = 0x02
KNOWN_FLAGS = FLAG_BODY | FLAG_FACE
MAX_SOURCE_ID_BYTES = 64
MTU_BUDGET = 1400  # joint stream과 같은 한도. 몸과 얼굴이 모두 있어도 이 안이다

DEFAULT_PORT = 39700  # 가안(이슈 #21). 어댑터(이슈 #168)와 같게 둔다
DEFAULT_SOURCE_ID = "webcam"

BODY_LANDMARKS = 33
BLENDSHAPES = 52
MATRIX_FLOATS = 16

# Pose Landmarker의 점 순서(MediaPipe 1.4.0 PoseLandmark). 패킷의 몸 점은 이 순서다.
LANDMARK_NAMES = (
    "nose",
    "left_eye_inner", "left_eye", "left_eye_outer",
    "right_eye_inner", "right_eye", "right_eye_outer",
    "left_ear", "right_ear",
    "mouth_left", "mouth_right",
    "left_shoulder", "right_shoulder",
    "left_elbow", "right_elbow",
    "left_wrist", "right_wrist",
    "left_pinky", "right_pinky",
    "left_index", "right_index",
    "left_thumb", "right_thumb",
    "left_hip", "right_hip",
    "left_knee", "right_knee",
    "left_ankle", "right_ankle",
    "left_heel", "right_heel",
    "left_foot_index", "right_foot_index",
)

# Face Landmarker 블렌드셰이프 모델의 출력 순서와 이름(MediaPipe 1.4.0 Blendshapes). 패킷의 블렌드셰이프는
# 이 순서다. _neutral과 ARKit 이름 51개이고 tongueOut은 없다. 추적기는 모델이 낸 이름으로 이 자리를 찾고,
# 이 목록에 없는 이름은 버리며 모델이 내지 않은 이름은 0이다.
BLENDSHAPE_NAMES = (
    "_neutral",
    "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight",
    "cheekPuff", "cheekSquintLeft", "cheekSquintRight",
    "eyeBlinkLeft", "eyeBlinkRight",
    "eyeLookDownLeft", "eyeLookDownRight", "eyeLookInLeft", "eyeLookInRight",
    "eyeLookOutLeft", "eyeLookOutRight", "eyeLookUpLeft", "eyeLookUpRight",
    "eyeSquintLeft", "eyeSquintRight", "eyeWideLeft", "eyeWideRight",
    "jawForward", "jawLeft", "jawOpen", "jawRight",
    "mouthClose", "mouthDimpleLeft", "mouthDimpleRight", "mouthFrownLeft", "mouthFrownRight",
    "mouthFunnel", "mouthLeft", "mouthLowerDownLeft", "mouthLowerDownRight",
    "mouthPressLeft", "mouthPressRight", "mouthPucker", "mouthRight",
    "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
    "mouthSmileLeft", "mouthSmileRight", "mouthStretchLeft", "mouthStretchRight",
    "mouthUpperUpLeft", "mouthUpperUpRight", "noseSneerLeft", "noseSneerRight",
)

assert len(LANDMARK_NAMES) == BODY_LANDMARKS
assert len(BLENDSHAPE_NAMES) == BLENDSHAPES == len(set(BLENDSHAPE_NAMES))

HEAD = struct.Struct("<4sBB")  # 매직, 버전, 표시
TIMING = struct.Struct("<IQ")  # 시퀀스, t0
LANDMARK = struct.Struct("<5f")  # x, y, z, visibility, presence
COUNT = struct.Struct("<B")

IDENTITY = (
    1.0, 0.0, 0.0, 0.0,
    0.0, 1.0, 0.0, 0.0,
    0.0, 0.0, 1.0, 0.0,
    0.0, 0.0, 0.0, 1.0,
)


@dataclass
class Landmark:
    x: float
    y: float
    z: float
    visibility: float
    presence: float


@dataclass
class Frame:
    source_id: str
    sequence: int
    t0_micros: int  # 카메라 프레임을 받은 벽시계 마이크로초
    landmarks: list = field(default_factory=list)  # 사람이 없으면 빈 목록, 있으면 Landmark 33개
    blendshapes: list = field(default_factory=list)  # 얼굴이 없으면 빈 목록, 있으면 BLENDSHAPE_NAMES 순서 52개
    face_matrix: tuple = ()  # 얼굴이 없으면 빈 튜플, 있으면 16개(행 우선)

    @property
    def has_body(self):
        return bool(self.landmarks)

    @property
    def has_face(self):
        return bool(self.blendshapes)


def _source(source_id):
    data = source_id.encode("utf-8")
    if not data:
        raise ValueError("source id must not be empty")
    if len(data) > MAX_SOURCE_ID_BYTES:
        raise ValueError(f"source id longer than {MAX_SOURCE_ID_BYTES} bytes: {source_id!r}")
    return bytes([len(data)]) + data


def encode(frame):
    if frame.landmarks and len(frame.landmarks) != BODY_LANDMARKS:
        raise ValueError(f"body needs {BODY_LANDMARKS} landmarks, got {len(frame.landmarks)}")
    if frame.blendshapes and len(frame.blendshapes) != BLENDSHAPES:
        raise ValueError(f"face needs {BLENDSHAPES} blendshapes, got {len(frame.blendshapes)}")
    if bool(frame.blendshapes) != bool(frame.face_matrix):
        raise ValueError("face needs both blendshapes and a matrix")
    if frame.face_matrix and len(frame.face_matrix) != MATRIX_FLOATS:
        raise ValueError(f"face matrix needs {MATRIX_FLOATS} values, got {len(frame.face_matrix)}")

    flags = (FLAG_BODY if frame.has_body else 0) | (FLAG_FACE if frame.has_face else 0)
    parts = [
        HEAD.pack(MAGIC, VERSION, flags),
        _source(frame.source_id),
        TIMING.pack(frame.sequence & 0xFFFFFFFF, frame.t0_micros & 0xFFFFFFFFFFFFFFFF),
        COUNT.pack(len(frame.landmarks)),
    ]
    for p in frame.landmarks:
        parts.append(LANDMARK.pack(p.x, p.y, p.z, p.visibility, p.presence))
    parts.append(COUNT.pack(len(frame.blendshapes)))
    if frame.blendshapes:
        parts.append(struct.pack(f"<{BLENDSHAPES}f", *frame.blendshapes))
        parts.append(struct.pack(f"<{MATRIX_FLOATS}f", *frame.face_matrix))
    data = b"".join(parts)
    if len(data) > MTU_BUDGET:
        raise ValueError(f"packet is {len(data)} bytes, over {MTU_BUDGET}")
    return data


def max_packet_size(source_id=DEFAULT_SOURCE_ID):
    """몸과 얼굴이 모두 있는 패킷의 길이."""
    return (HEAD.size + 1 + len(source_id.encode("utf-8")) + TIMING.size
            + 1 + BODY_LANDMARKS * LANDMARK.size
            + 1 + BLENDSHAPES * 4 + MATRIX_FLOATS * 4)


def decode(data):
    """패킷 하나를 Frame으로 읽는다. 머리, 표시, 개수, 길이가 틀리면 ValueError."""
    view = memoryview(data)
    if len(view) < HEAD.size + 1:
        raise ValueError("packet too short")
    magic, version, flags = HEAD.unpack_from(view, 0)
    if magic != MAGIC:
        raise ValueError(f"bad magic {bytes(magic)!r}")
    if version != VERSION:
        raise ValueError(f"unsupported version {version}")
    if flags & ~KNOWN_FLAGS:
        raise ValueError(f"unknown flags 0x{flags:02x}")
    pos = HEAD.size
    n = view[pos]
    pos += 1
    if n == 0 or pos + n > len(view):
        raise ValueError("bad source id")
    source_id = bytes(view[pos:pos + n]).decode("utf-8")
    pos += n
    if pos + TIMING.size + 1 > len(view):
        raise ValueError("packet too short")
    sequence, t0 = TIMING.unpack_from(view, pos)
    pos += TIMING.size

    body_count = view[pos]
    pos += 1
    if body_count != (BODY_LANDMARKS if flags & FLAG_BODY else 0):
        raise ValueError(f"landmark count {body_count} does not match flags 0x{flags:02x}")
    landmarks = []
    for _ in range(body_count):
        if pos + LANDMARK.size > len(view):
            raise ValueError("packet too short")
        landmarks.append(Landmark(*LANDMARK.unpack_from(view, pos)))
        pos += LANDMARK.size

    if pos + 1 > len(view):
        raise ValueError("packet too short")
    face_count = view[pos]
    pos += 1
    if face_count != (BLENDSHAPES if flags & FLAG_FACE else 0):
        raise ValueError(f"blendshape count {face_count} does not match flags 0x{flags:02x}")
    blendshapes, matrix = [], ()
    if face_count:
        size = (BLENDSHAPES + MATRIX_FLOATS) * 4
        if pos + size > len(view):
            raise ValueError("packet too short")
        blendshapes = list(struct.unpack_from(f"<{BLENDSHAPES}f", view, pos))
        pos += BLENDSHAPES * 4
        matrix = struct.unpack_from(f"<{MATRIX_FLOATS}f", view, pos)
        pos += MATRIX_FLOATS * 4
    if pos != len(view):
        raise ValueError(f"{len(view) - pos} trailing bytes")
    return Frame(source_id, sequence, t0, landmarks, blendshapes, tuple(matrix))



def number(value, missing):
    """MediaPipe 값을 float로. 비어 있으면(None) missing이다. 유한하지 않은 값은 그대로 둔다(어댑터가 거른다)."""
    return missing if value is None else float(value)
