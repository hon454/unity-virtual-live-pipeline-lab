"""BVH 파일을 읽어 뼈 계층, 채널, 프레임 값을 돌려준다. 표준 라이브러리만 쓴다.

뼈 매핑과 좌표계 변환은 하지 않는다(ADR-0001). 오일러 각을 쿼터니언으로 바꾸는 일만
여기서 한다. 쿼터니언은 (x, y, z, w) 순서이고 BVH 파일의 좌표계 그대로다.
"""

import math
from dataclasses import dataclass, field

POSITION_CHANNELS = ("Xposition", "Yposition", "Zposition")
ROTATION_CHANNELS = ("Xrotation", "Yrotation", "Zrotation")
_AXES = {"Xrotation": (1.0, 0.0, 0.0), "Yrotation": (0.0, 1.0, 0.0), "Zrotation": (0.0, 0.0, 1.0)}


class BvhError(ValueError):
    pass


@dataclass
class BvhJoint:
    name: str
    parent: int  # 부모 관절 번호, 루트는 -1. 부모가 자식보다 앞에 온다
    offset: tuple  # 부모로부터의 기준 오프셋 (x, y, z), 파일 단위
    channels: list  # 파일에 적힌 순서 그대로
    channel_start: int  # 프레임 한 줄에서 이 관절의 첫 채널 위치


@dataclass
class BvhClip:
    path: str
    joints: list
    frame_time: float  # 초
    frames: list = field(default_factory=list)  # 프레임마다 float 리스트

    @property
    def frame_count(self):
        return len(self.frames)

    @property
    def channel_count(self):
        return sum(len(j.channels) for j in self.joints)

    def joint_index(self, name):
        for i, joint in enumerate(self.joints):
            if joint.name == name:
                return i
        raise KeyError(name)


def load(path):
    with open(path, "r", encoding="utf-8") as f:
        return parse(f.read(), str(path))


def parse(text, path="<string>"):
    tokens = text.split()
    pos = 0

    def take():
        nonlocal pos
        if pos >= len(tokens):
            raise BvhError(f"{path}: unexpected end of file")
        token = tokens[pos]
        pos += 1
        return token

    def expect(word):
        token = take()
        if token != word:
            raise BvhError(f"{path}: expected {word!r}, got {token!r}")

    def take_float():
        token = take()
        try:
            return float(token)
        except ValueError:
            raise BvhError(f"{path}: expected a number, got {token!r}") from None

    joints = []
    channel_cursor = 0

    def read_joint(parent):
        nonlocal channel_cursor
        name = take()
        expect("{")
        expect("OFFSET")
        offset = (take_float(), take_float(), take_float())
        channels = []
        if tokens[pos] == "CHANNELS":
            take()
            count = int(take())
            channels = [take() for _ in range(count)]
            for channel in channels:
                if channel not in POSITION_CHANNELS and channel not in ROTATION_CHANNELS:
                    raise BvhError(f"{path}: unknown channel {channel!r} in {name}")
        index = len(joints)
        joints.append(BvhJoint(name, parent, offset, channels, channel_cursor))
        channel_cursor += len(channels)
        while True:
            token = take()
            if token == "JOINT":
                read_joint(index)
            elif token == "End":
                expect("Site")
                expect("{")
                expect("OFFSET")
                take_float(), take_float(), take_float()
                expect("}")
            elif token == "}":
                return
            else:
                raise BvhError(f"{path}: unexpected {token!r} in {name}")

    expect("HIERARCHY")
    expect("ROOT")
    read_joint(-1)
    if tokens[pos] == "ROOT":
        raise BvhError(f"{path}: more than one ROOT is not supported")

    expect("MOTION")
    expect("Frames:")
    frame_count = int(take())
    expect("Frame")
    expect("Time:")
    frame_time = take_float()
    if frame_time <= 0:
        raise BvhError(f"{path}: frame time must be positive")

    width = channel_cursor
    values = tokens[pos:]
    if len(values) != frame_count * width:
        raise BvhError(
            f"{path}: expected {frame_count} frames x {width} channels, got {len(values)} values"
        )
    frames = [
        [float(v) for v in values[i * width:(i + 1) * width]] for i in range(frame_count)
    ]
    return BvhClip(path, joints, frame_time, frames)


# ---- 쿼터니언 (x, y, z, w) ----


def quat_axis_angle(axis, degrees):
    half = math.radians(degrees) * 0.5
    s = math.sin(half)
    return (axis[0] * s, axis[1] * s, axis[2] * s, math.cos(half))


def quat_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    )


def quat_rotate(q, v):
    x, y, z, w = quat_mul(quat_mul(q, (v[0], v[1], v[2], 0.0)), (-q[0], -q[1], -q[2], q[3]))
    return (x, y, z)


IDENTITY = (0.0, 0.0, 0.0, 1.0)


def euler_to_quat(channels, degrees):
    """BVH 회전 채널을 쿼터니언으로 바꾼다.

    BVH는 채널을 적힌 순서대로 곱한다: "Zrotation Xrotation Yrotation"이면
    R = Rz * Rx * Ry이고 v' = R v다. 각은 도 단위다.
    """
    q = IDENTITY
    for channel, value in zip(channels, degrees):
        q = quat_mul(q, quat_axis_angle(_AXES[channel], value))
    return q


def joint_local(joint, frame):
    """한 프레임에서 관절의 로컬 위치와 로컬 회전을 돌려준다.

    위치 채널이 있으면 그 값이 OFFSET을 대신한다(BVH 규약). 없으면 OFFSET이다.
    """
    position = list(joint.offset)
    rot_channels = []
    rot_values = []
    for k, channel in enumerate(joint.channels):
        value = frame[joint.channel_start + k]
        if channel in POSITION_CHANNELS:
            position[POSITION_CHANNELS.index(channel)] = value
        else:
            rot_channels.append(channel)
            rot_values.append(value)
    return tuple(position), euler_to_quat(rot_channels, rot_values)


def motion_root_index(clip):
    """몸의 이동을 싣는 관절을 고른다: 위치 채널 값이 클립 안에서 바뀌는 첫 관절.

    모캡 BVH는 흔히 고정된 맨 위 관절(여기서는 joint_Root) 아래에 Hips를 두고
    Hips의 위치 채널로 이동을 싣는다. 그런 관절이 없으면 루트(0번)다.
    """
    for i, joint in enumerate(clip.joints):
        cols = [joint.channel_start + k for k, c in enumerate(joint.channels) if c in POSITION_CHANNELS]
        for col in cols:
            first = clip.frames[0][col]
            if any(abs(frame[col] - first) > 1e-3 for frame in clip.frames):
                return i
    return 0


def world_position(clip, frame, index):
    """관절의 세계 위치를 BVH 좌표계와 단위 그대로 계산한다."""
    chain = []
    i = index
    while i >= 0:
        chain.append(i)
        i = clip.joints[i].parent
    position = (0.0, 0.0, 0.0)
    rotation = IDENTITY
    for i in reversed(chain):
        local_pos, local_rot = joint_local(clip.joints[i], frame)
        offset = quat_rotate(rotation, local_pos)
        position = (position[0] + offset[0], position[1] + offset[1], position[2] + offset[2])
        rotation = quat_mul(rotation, local_rot)
    return position
