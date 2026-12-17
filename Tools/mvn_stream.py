"""MVN 실시간 스트림 형식의 자세 메시지 02(쿼터니언)를 만들고 읽는다.

명세는 이슈 #20에 링크된 실시간 스트림 프로토콜 문서(MV0305P 개정 N)다. 쪽 번호는 문서에 찍힌 번호다.
여기서 쓰는 것만 요약한다.

- 모든 값은 big-endian이다(3쪽 2.4, 9쪽 2.5.11). ID 문자열만 ASCII 그대로다.
- 헤더 24바이트(4쪽 2.4.1, 6–7쪽): ID 문자열 6바이트("MXTP02"), 표본 번호 u32, 데이터그램 번호 u8(최상위
  비트가 "이 표본의 마지막". 한 데이터그램에 다 들어가면 0x80), 항목 수 u8, 시각 u32(ms), 캐릭터 ID u8,
  몸 분절 수 u8(23), 소품 수 u8, 손가락 분절 수 u8, 예비 2바이트, 페이로드 크기 u16.
- 메시지 02 항목(4–5쪽, 7–8쪽): 분절마다 32바이트. 분절 ID i32, 위치 x, y, z(f32, cm), 방향 q1–q4(f32,
  re, i, j, k). 전역 값, Z 위, 오른손 좌표계.
- 분절 ID는 분절 번호 + 1이다(13쪽 표 1). 항목은 몸, 소품, 손가락 순서이고 없는 항목은 건너뛴다(7쪽 2.5.1).

이 모듈은 형식만 안다. BVH 뼈대를 MVN 분절로 바꾸는 일은 mvn_udp_sender.py가 한다.
"""

import struct
from dataclasses import dataclass, field

MESSAGE_ID = b"MXTP02"
HEADER = struct.Struct(">6sIBBIBBBB2sH")
SEGMENT = struct.Struct(">i3f4f")
LAST_DATAGRAM = 0x80  # 데이터그램 번호의 최상위 비트: 이 표본의 마지막 데이터그램
BODY_SEGMENTS = 23
DEFAULT_PORT = 9763  # 명세의 기본 포트(3쪽 2.3)

# 13쪽 표 1의 분절 번호 순서. 패킷의 분절 ID는 번호 + 1이다.
SEGMENT_NAMES = (
    "Pelvis", "L5", "L3", "T12", "T8", "Neck", "Head",
    "RightShoulder", "RightUpperArm", "RightForeArm", "RightHand",
    "LeftShoulder", "LeftUpperArm", "LeftForeArm", "LeftHand",
    "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToe",
    "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToe",
)

assert HEADER.size == 24 and SEGMENT.size == 32 and len(SEGMENT_NAMES) == BODY_SEGMENTS


@dataclass
class Segment:
    segment_id: int  # 분절 번호 + 1
    position: tuple  # (x, y, z) cm, Z 위 오른손
    orientation: tuple  # (re, i, j, k)


@dataclass
class Datagram:
    sample_counter: int
    datagram_counter: int
    time_ms: int
    character_id: int
    body_segments: int
    props: int
    fingers: int
    payload_size: int
    segments: list = field(default_factory=list)


def encode(sample_counter, time_ms, segments, character_id=0):
    """몸 분절만 담은 메시지 02 데이터그램 하나. segments는 Segment 목록이고 그 순서대로 쓴다."""
    payload = b"".join(
        SEGMENT.pack(s.segment_id, *s.position, *s.orientation) for s in segments
    )
    header = HEADER.pack(
        MESSAGE_ID,
        sample_counter & 0xFFFFFFFF,
        LAST_DATAGRAM,
        len(segments),
        time_ms & 0xFFFFFFFF,
        character_id,
        BODY_SEGMENTS,
        0,  # 소품
        0,  # 손가락
        b"\x00\x00",
        len(payload),
    )
    return header + payload


def decode(data):
    """메시지 02 데이터그램을 읽는다. 다른 메시지이거나 길이가 맞지 않으면 None."""
    if len(data) < HEADER.size or data[:6] != MESSAGE_ID:
        return None
    (_, sample, dgram, items, time_ms, character, body, props, fingers, _,
     payload_size) = HEADER.unpack_from(data)
    if payload_size != len(data) - HEADER.size or payload_size != items * SEGMENT.size:
        return None
    segments = []
    for k in range(items):
        sid, x, y, z, q1, q2, q3, q4 = SEGMENT.unpack_from(data, HEADER.size + k * SEGMENT.size)
        segments.append(Segment(sid, (x, y, z), (q1, q2, q3, q4)))
    return Datagram(sample, dgram, time_ms, character, body, props, fingers, payload_size, segments)
