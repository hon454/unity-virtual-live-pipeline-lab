"""송신기에 넣는 결함 단계(M2). 시드를 고정해 같은 옵션이면 같은 프레임, 같은 관절에 결함이 든다.

단계는 bvh_udp_sender.Sender의 stages에 끼우는 호출 가능 객체다. 프레임 하나를 받아 보낼
프레임 목록(0개 이상)을 돌려준다. 시퀀스는 단계 앞에서 매기므로 버린 프레임은 받는 쪽에서
시퀀스 빈칸으로 보인다.

- 끊김(Dropout): 구간 동안 프레임을 보내지 않는다.
- 가림(Occlusion): 구간 동안 관절 묶음의 신뢰도를 0으로 보낸다. 회전 값은 그대로 싣는다.
- 떨림(Jitter): 관절 묶음의 로컬 회전마다 작은 무작위 회전을 오른쪽에 곱한다(관절 자기 축 기준).
  무작위 회전은 프레임마다 새로 뽑는 회전 벡터이고, 세 성분이 서로 독립인 평균 0 정규 분포라
  방향은 고르고 크기는 세기 σ(도)가 회전각의 RMS가 되게 성분마다 표준 편차 σ/√3이다.
  기본은 실행 내내 떨리고, RATE:SECONDS를 주면 끊김·가림과 같은 방식의 구간 동안만 떨린다.

구간은 프레임마다 확률 p로 시작하고 정해진 길이(프레임 수)만큼 이어진다. 구간 사이의 간격은
기하 분포라 평균이 1/p이고, 결함이 든 프레임의 비율이 rate가 되게 p = rate / (길이 × (1 - rate))로
잡는다. 난수는 프레임마다 한 번씩 뽑는다. 그래서 같은 시드와 같은 옵션이면 결함이 든 프레임은
프레임 순번(송신기가 만든 몇 번째 프레임인지)으로 정해지고, 다른 단계가 무엇을 하든 바뀌지 않는다.

결함 로그(FaultLog)는 구간마다 JSON 한 줄을 쓴다. 나중의 비교 표(measurement.md "결함 비교")가
이 줄을 읽는다. 형식은 FaultLog 참고.

켜고 끄기(#94): 단계마다 enabled가 있다(기본 켜짐). 꺼진 단계도 프레임마다 난수를 켜졌을 때와 똑같이
뽑고 결과만 프레임에 싣지 않는다. 그래서 결함 위치는 켜고 끈 이력과 상관없이 프레임 순번으로 정해지고,
같은 시드와 같은 시점(시퀀스)에 켜고 끄면 결과가 같다. 끈 동안의 프레임은 그 결함이 없는 출력과 같고,
켠 동안의 프레임은 처음부터 켜 둔 출력과 같다. 실행 중에 켜고 끄는 제어 입력은 sender_control.py다.
"""

import json
import math
import random

# 반다이남코 클립(BVH 원본 관절 이름) 기준의 관절 묶음. 묶음 대신 관절 이름을 +로 이어 줘도 된다.
JOINT_GROUPS = {
    "left-arm": ("UpperArm_L", "LowerArm_L", "Hand_L"),
    "right-arm": ("UpperArm_R", "LowerArm_R", "Hand_R"),
    "left-leg": ("UpperLeg_L", "LowerLeg_L", "Foot_L", "Toes_L"),
    "right-leg": ("UpperLeg_R", "LowerLeg_R", "Foot_R", "Toes_R"),
    "head": ("Neck", "Head"),
}

ALL_JOINTS = "all"  # 떨림에서 모든 관절을 뜻하는 묶음 이름

LOG_FORMAT = 1


def _segment_frames(seconds, frame_interval):
    return max(1, round(seconds / frame_interval))


def _start_probability(rate, frames):
    if rate <= 0:
        return 0.0
    return min(1.0, rate / (frames * (1.0 - rate)))


class _Segments:
    """프레임마다 한 번 불러 지금 프레임이 결함 구간 안인지 알려 준다."""

    def __init__(self, rng, rate, frames):
        self.rng = rng
        self.frames = frames
        self.p = _start_probability(rate, frames)
        self.remaining = 0

    def next(self):
        roll = self.rng.random()  # 상태와 상관없이 매 프레임 한 번 뽑는다
        if self.remaining == 0 and roll < self.p:
            self.remaining = self.frames
        if self.remaining == 0:
            return False
        self.remaining -= 1
        return True


def _rng(seed, kind, index):
    # 문자열 시드는 해시 무작위화 없이 늘 같은 난수열을 준다
    return random.Random(f"{seed}:{kind}:{index}")


class Dropout:
    """구간 동안 프레임을 보내지 않는다."""

    kind = "dropout"

    def __init__(self, rate, seconds, frame_interval, seed=0, index=0, log=None):
        _check(rate, seconds)
        self.rate = rate
        self.seconds = seconds
        self.segments = _Segments(_rng(seed, self.kind, index), rate,
                                  _segment_frames(seconds, frame_interval))
        self.log = log
        self.key = f"{self.kind}:{index}"
        self.enabled = True

    def describe(self):
        return {"kind": self.kind, "rate": self.rate, "seconds": self.seconds,
                "frames": self.segments.frames}

    def __call__(self, frame):
        if self.segments.next() and self.enabled:
            if self.log:
                self.log.mark(self.key, self.kind, frame.sequence, [])
            return []
        if self.log:
            self.log.clear(self.key)
        return [frame]


class Occlusion:
    """구간 동안 joints(관절 이름)의 신뢰도를 0으로 보낸다. 회전 값은 그대로다."""

    kind = "occlusion"

    def __init__(self, joints, rate, seconds, frame_interval, skeletons, seed=0, index=0,
                 log=None, name=None):
        """skeletons: 뼈대 ID → 관절 이름 목록. 프레임의 뼈대에서 관절 번호를 찾는다."""
        _check(rate, seconds)
        self.joints = tuple(joints)
        self.name = name or "+".join(self.joints)
        self.rate = rate
        self.seconds = seconds
        self.segments = _Segments(_rng(seed, self.kind, index), rate,
                                  _segment_frames(seconds, frame_interval))
        self.log = log
        self.key = f"{self.kind}:{index}"
        self.enabled = True
        self._indices = {}
        for skeleton_id, names in skeletons.items():
            found = [i for i, n in enumerate(names) if n in self.joints]
            if not found:
                raise ValueError(f"occlusion group {self.name}: no joint of {list(self.joints)} "
                                 f"in skeleton {skeleton_id:08x}")
            self._indices[skeleton_id] = found

    def describe(self):
        return {"kind": self.kind, "group": self.name, "joints": list(self.joints),
                "rate": self.rate, "seconds": self.seconds, "frames": self.segments.frames}

    def __call__(self, frame):
        if not self.segments.next() or not self.enabled:
            if self.log:
                self.log.clear(self.key)
            return [frame]
        indices = self._indices.get(frame.skeleton_id, [])
        confidences = list(frame.confidences or [1.0] * len(frame.rotations))
        for i in indices:
            confidences[i] = 0.0
        frame.confidences = confidences
        if self.log:
            self.log.mark(self.key, self.kind, frame.sequence, list(self.joints))
        return [frame]


def _quat_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    )


def _rotation_vector_quat(vx, vy, vz):
    """회전 벡터(라디안, 방향이 축, 길이가 각) → 쿼터니언 (x, y, z, w)."""
    angle = math.sqrt(vx * vx + vy * vy + vz * vz)
    if angle < 1e-12:
        return (0.0, 0.0, 0.0, 1.0)
    s = math.sin(angle * 0.5) / angle
    return (vx * s, vy * s, vz * s, math.cos(angle * 0.5))


class Jitter:
    """joints(관절 이름, 또는 ALL_JOINTS)의 로컬 회전에 작은 무작위 회전을 곱한다.

    degrees는 프레임마다 뽑는 무작위 회전각의 RMS(도)다. rate가 None이면 실행 내내 떨리고,
    아니면 rate·seconds의 구간 동안만 떨린다. 구간 난수와 잡음 난수는 따로 둬서 잡음을 몇 개
    뽑든 구간 위치가 바뀌지 않는다. 신뢰도는 건드리지 않는다.
    """

    kind = "jitter"

    def __init__(self, joints, degrees, frame_interval, skeletons, rate=None, seconds=None,
                 seed=0, index=0, log=None, name=None):
        _check_degrees(degrees)
        if rate is not None:
            _check(rate, seconds)
        self.joints = tuple(joints)
        self.name = name or "+".join(self.joints)
        self.degrees = degrees
        self.rate = rate
        self.seconds = seconds
        self.segments = None
        if rate is not None:
            self.segments = _Segments(_rng(seed, self.kind, index), rate,
                                      _segment_frames(seconds, frame_interval))
        self.noise = _rng(seed, self.kind + "-noise", index)
        self.sigma = math.radians(degrees) / math.sqrt(3.0)  # 성분마다의 표준 편차
        self.log = log
        self.key = f"{self.kind}:{index}"
        self.enabled = True
        self._indices = {}
        for skeleton_id, names in skeletons.items():
            if self.joints == (ALL_JOINTS,):
                found = list(range(len(names)))
            else:
                found = [i for i, n in enumerate(names) if n in self.joints]
            if not found:
                raise ValueError(f"jitter group {self.name}: no joint of {list(self.joints)} "
                                 f"in skeleton {skeleton_id:08x}")
            self._indices[skeleton_id] = found

    def describe(self):
        out = {"kind": self.kind, "group": self.name, "joints": list(self.joints),
               "degrees": self.degrees, "distribution": "gaussian-rotation-vector-rms"}
        if self.segments is not None:
            out.update({"rate": self.rate, "seconds": self.seconds,
                        "frames": self.segments.frames})
        return out

    def __call__(self, frame):
        active = self.segments.next() if self.segments is not None else True
        if not active or self.degrees == 0:
            if self.log:
                self.log.clear(self.key)
            return [frame]
        rotations = list(frame.rotations)
        for i in self._indices.get(frame.skeleton_id, []):
            # 꺼져 있어도 잡음은 똑같이 뽑는다. 그래야 다시 켰을 때 처음부터 켜 둔 것과 같은 잡음이다
            noise = _rotation_vector_quat(self.noise.gauss(0.0, self.sigma),
                                          self.noise.gauss(0.0, self.sigma),
                                          self.noise.gauss(0.0, self.sigma))
            rotations[i] = _quat_mul(rotations[i], noise)
        if not self.enabled:
            if self.log:
                self.log.clear(self.key)
            return [frame]
        frame.rotations = rotations
        if self.log:
            self.log.mark(self.key, self.kind, frame.sequence, list(self.joints),
                          degrees=self.degrees)
        return [frame]


def _check_degrees(degrees):
    if not 0 <= degrees <= 180 or math.isnan(degrees):
        raise ValueError("jitter degrees must be in [0, 180]")


def _check(rate, seconds):
    if not 0 <= rate < 1:
        raise ValueError("rate must be in [0, 1)")
    if seconds <= 0:
        raise ValueError("seconds must be positive")


class FaultLog:
    """결함 구간을 JSON 한 줄씩 쓴다. write는 str -> None이다(파일의 write나 print).

    첫 줄은 설정이다: {"type": "config", "format": 1, "seed": 7, "faults": [...]}.
    그 뒤 구간이 끝날 때마다 한 줄을 쓴다:
        {"type": "fault", "kind": "occlusion", "joints": ["UpperArm_L", ...],
         "first_sequence": 120, "last_sequence": 134, "frames": 15,
         "start_micros": ..., "end_micros": ...}
    떨림 구간 줄에는 "degrees"(회전각의 RMS, 도)가 더 붙는다. 관절이 모든 관절이면 joints는 ["all"]이다.
    sequence는 프레임 패킷의 시퀀스(양 끝 포함)다. 끊김 구간의 시퀀스는 받는 쪽에 오지 않는다.
    *_micros는 그 구간의 첫·마지막 프레임을 처리한 때의 송신 기기 벽시계로, 패킷의 t0와 같은 시계다.
    close()에서 아직 끝나지 않은 구간은 "open": true를 붙여 쓴다.

    제어 입력(sender_control.py)이 켜져 있으면 설정 줄에 "control": {"port": 39601,
    "enabled": {"dropout": true, ...}}(시작할 때 켜진 종류)이 붙고, 실행 중에 켜고 끌 때마다 한 줄을 쓴다:
        {"type": "control", "kind": "dropout", "enabled": false, "sequence": 840, "micros": ...}
    sequence는 그 상태로 만든 첫 프레임의 시퀀스다. 같은 시드에서 이 줄들의 (sequence, kind, enabled)를
    같게 주면 같은 출력이 나온다.
    """

    def __init__(self, write, clock):
        self.write = write
        self.clock = clock
        self._open = {}  # key -> 구간 기록
        self.segments = 0

    def config(self, seed, stages, control=None):
        record = {"type": "config", "format": LOG_FORMAT, "seed": seed,
                  "faults": [s.describe() for s in stages]}
        if control is not None:
            record["control"] = control
        self._emit(record)

    def control(self, kind, enabled, sequence):
        self._emit({"type": "control", "kind": kind, "enabled": enabled, "sequence": sequence,
                    "micros": self.clock()})

    def mark(self, key, kind, sequence, joints, **extra):
        """extra는 구간을 열 때 joints 다음에 붙는 필드다(떨림의 degrees)."""
        now = self.clock()
        segment = self._open.get(key)
        if segment is None:
            self._open[key] = {"type": "fault", "kind": kind, "joints": joints, **extra,
                               "first_sequence": sequence, "last_sequence": sequence, "frames": 1,
                               "start_micros": now, "end_micros": now}
            return
        segment["last_sequence"] = sequence
        segment["frames"] += 1
        segment["end_micros"] = now

    def clear(self, key):
        segment = self._open.pop(key, None)
        if segment is not None:
            self._emit(segment)

    def close(self):
        for key in list(self._open):
            segment = self._open.pop(key)
            segment["open"] = True
            self._emit(segment)

    def _emit(self, record):
        if record.get("type") == "fault":
            self.segments += 1
        self.write(json.dumps(record, ensure_ascii=False))


def parse_dropout(text):
    """'RATE:SECONDS' (예: 0.05:0.5) → (rate, seconds)."""
    parts = text.split(":")
    if len(parts) != 2:
        raise ValueError(f"--fault-dropout takes RATE:SECONDS, got {text!r}")
    rate, seconds = float(parts[0]), float(parts[1])
    _check(rate, seconds)
    return rate, seconds


def parse_occlusion(text):
    """'GROUP:RATE:SECONDS' (예: left-arm:0.1:1.0) → (묶음 이름, 관절 이름들, rate, seconds).

    GROUP은 JOINT_GROUPS의 이름이거나 관절 이름을 +로 이은 것이다(예: Neck+Head).
    """
    parts = text.split(":")
    if len(parts) != 3:
        raise ValueError(f"--fault-occlusion takes GROUP:RATE:SECONDS, got {text!r}")
    group = parts[0]
    joints = JOINT_GROUPS.get(group) or tuple(j for j in group.split("+") if j)
    if not joints:
        raise ValueError(f"empty occlusion group in {text!r}")
    rate, seconds = float(parts[1]), float(parts[2])
    _check(rate, seconds)
    return group, joints, rate, seconds


def parse_jitter(text):
    """'GROUP:DEGREES[:RATE:SECONDS]' (예: all:2, left-arm:5:0.2:1.0)
    → (묶음 이름, 관절 이름들, degrees, rate 또는 None, seconds 또는 None).

    GROUP은 all(모든 관절), JOINT_GROUPS의 이름, 관절 이름을 +로 이은 것 중 하나다.
    RATE:SECONDS가 없으면 실행 내내 떨린다.
    """
    parts = text.split(":")
    if len(parts) not in (2, 4):
        raise ValueError(f"--fault-jitter takes GROUP:DEGREES[:RATE:SECONDS], got {text!r}")
    group = parts[0]
    if group == ALL_JOINTS:
        joints = (ALL_JOINTS,)
    else:
        joints = JOINT_GROUPS.get(group) or tuple(j for j in group.split("+") if j)
    if not joints:
        raise ValueError(f"empty jitter group in {text!r}")
    degrees = float(parts[1])
    _check_degrees(degrees)
    rate = seconds = None
    if len(parts) == 4:
        rate, seconds = float(parts[2]), float(parts[3])
        _check(rate, seconds)
    return group, joints, degrees, rate, seconds


def build_stages(dropout, occlusions, seed, frame_interval, skeletons, log=None, jitters=()):
    """옵션으로 결함 단계 목록을 만든다. 떨림, 가림, 끊김 순서로 둔다.

    dropout: (rate, seconds) 또는 None. occlusions: parse_occlusion 결과의 목록.
    jitters: parse_jitter 결과의 목록. rate나 세기가 0인 결함은 넣지 않는다.
    떨림을 가림 앞에 둬서, 가린 관절에도 떨린 회전 값이 실린다.
    """
    stages = []
    for i, (group, joints, degrees, rate, seconds) in enumerate(jitters):
        if degrees > 0 and (rate is None or rate > 0):
            stages.append(Jitter(joints, degrees, frame_interval, skeletons, rate=rate,
                                 seconds=seconds, seed=seed, index=i, log=log, name=group))
    for i, (group, joints, rate, seconds) in enumerate(occlusions):
        if rate > 0:
            stages.append(Occlusion(joints, rate, seconds, frame_interval, skeletons,
                                    seed=seed, index=i, log=log, name=group))
    if dropout and dropout[0] > 0:
        stages.append(Dropout(dropout[0], dropout[1], frame_interval, seed=seed, log=log))
    return stages
