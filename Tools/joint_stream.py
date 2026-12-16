"""joint stream UDP 패킷(버전 1)을 만들고 읽는다.

바이트 배치는 Docs/ARCHITECTURE.md "UDP 패킷"과 ADR-0001을 따르고, C# 코덱
(Assets/VirtualLive/Input/Wire/JointStreamCodec.cs)과 바이트 단위로 같아야 한다.
EditMode 테스트 JointStreamFixtureTests가 이 모듈이 만든 고정값을 C#에서 읽어 확인한다.
모든 값은 리틀 엔디언, 문자열은 길이 1바이트 + UTF-8이다.
"""

import struct
import zlib
from dataclasses import dataclass, field

MAGIC = b"VLJS"
VERSION = 1
TYPE_SKELETON = 1
TYPE_FRAME = 2
MAX_SOURCE_ID_BYTES = 64
MAX_JOINT_NAME_BYTES = 64
MAX_JOINTS = 128
MTU_BUDGET = 1400  # 프레임 패킷은 이 안에 들어가야 한다

DEFAULT_PORT = 39600


@dataclass
class Joint:
    name: str
    parent: int
    offset: tuple  # (x, y, z), 송신기 단위


@dataclass
class Skeleton:
    source_id: str
    skeleton_id: int
    joints: list


@dataclass
class Frame:
    source_id: str
    skeleton_id: int
    sequence: int
    t0_micros: int
    root_position: tuple
    rotations: list  # 관절마다 (x, y, z, w)
    confidences: list = field(default_factory=list)  # 관절마다 0~1


def _short_string(value, max_bytes, what):
    data = value.encode("utf-8")
    if len(data) > max_bytes:
        raise ValueError(f"{what} longer than {max_bytes} bytes: {value!r}")
    return bytes([len(data)]) + data


def _header(packet_type, skeleton_id, source_id):
    source = _short_string(source_id, MAX_SOURCE_ID_BYTES, "source id")
    if len(source) == 1:
        raise ValueError("source id must not be empty")
    return MAGIC + struct.pack("<BBI", VERSION, packet_type, skeleton_id & 0xFFFFFFFF) + source


def _skeleton_body(joints):
    if len(joints) > MAX_JOINTS:
        raise ValueError(f"too many joints: {len(joints)}")
    parts = [struct.pack("<H", len(joints))]
    for i, joint in enumerate(joints):
        if not (-1 <= joint.parent < i):
            raise ValueError(f"parent of joint {i} must come before it: {joint.parent}")
        parts.append(_short_string(joint.name, MAX_JOINT_NAME_BYTES, "joint name"))
        parts.append(struct.pack("<h3f", joint.parent, *joint.offset))
    return b"".join(parts)


def skeleton_id_for(joints):
    """뼈대 내용(이름, 부모, 오프셋)에서 뼈대 ID를 만든다. 뼈대가 바뀌면 ID도 바뀐다."""
    return zlib.crc32(_skeleton_body(joints))


def encode_confidence(value):
    """[0, 1]을 0~255로 바꾼다. C#의 Mathf.RoundToInt처럼 반올림은 짝수 쪽이다."""
    if value != value:  # NaN
        return 0
    return int(round(min(1.0, max(0.0, value)) * 255.0))


def encode_skeleton(skeleton):
    return _header(TYPE_SKELETON, skeleton.skeleton_id, skeleton.source_id) + _skeleton_body(
        skeleton.joints
    )


def encode_frame(frame):
    count = len(frame.rotations)
    if count > MAX_JOINTS:
        raise ValueError(f"too many joints: {count}")
    confidences = frame.confidences or [1.0] * count
    if len(confidences) != count:
        raise ValueError("one confidence per joint")
    parts = [
        _header(TYPE_FRAME, frame.skeleton_id, frame.source_id),
        struct.pack(
            "<IQ3fH",
            frame.sequence & 0xFFFFFFFF,
            frame.t0_micros,
            *frame.root_position,
            count,
        ),
    ]
    for q, c in zip(frame.rotations, confidences):
        parts.append(struct.pack("<4fB", q[0], q[1], q[2], q[3], encode_confidence(c)))
    return b"".join(parts)


# ---- 읽기: 받는 스크립트와 테스트용. 깨진 패킷은 None ----


class _Reader:
    def __init__(self, data, start):
        self.data = data
        self.pos = start

    def take(self, fmt):
        size = struct.calcsize(fmt)
        if self.pos + size > len(self.data):
            raise ValueError("short packet")
        values = struct.unpack_from(fmt, self.data, self.pos)
        self.pos += size
        return values

    def short_string(self, max_bytes):
        (length,) = self.take("<B")
        if length > max_bytes:
            raise ValueError("string too long")
        (raw,) = self.take(f"<{length}s")
        return raw.decode("utf-8")


def peek_type(data):
    if len(data) < 11 or data[:4] != MAGIC or data[4] != VERSION:
        return None
    return data[5] if data[5] in (TYPE_SKELETON, TYPE_FRAME) else None


def decode(data):
    """패킷을 Skeleton이나 Frame으로 읽는다. 깨졌으면 None을 돌려준다."""
    packet_type = peek_type(data)
    if packet_type is None:
        return None
    try:
        r = _Reader(data, 6)
        (skeleton_id,) = r.take("<I")
        source_id = r.short_string(MAX_SOURCE_ID_BYTES)
        if not source_id:
            return None
        if packet_type == TYPE_SKELETON:
            (count,) = r.take("<H")
            if count > MAX_JOINTS:
                return None
            joints = []
            for i in range(count):
                name = r.short_string(MAX_JOINT_NAME_BYTES)
                parent, x, y, z = r.take("<h3f")
                if not (-1 <= parent < i):
                    return None
                joints.append(Joint(name, parent, (x, y, z)))
            if r.pos != len(data):
                return None
            return Skeleton(source_id, skeleton_id, joints)
        sequence, t0, rx, ry, rz, count = r.take("<IQ3fH")
        if count > MAX_JOINTS or len(data) - r.pos != count * 17:
            return None
        rotations, confidences = [], []
        for _ in range(count):
            x, y, z, w, c = r.take("<4fB")
            rotations.append((x, y, z, w))
            confidences.append(c / 255.0)
        return Frame(source_id, skeleton_id, sequence, t0, (rx, ry, rz), rotations, confidences)
    except (ValueError, UnicodeDecodeError, struct.error):
        return None
