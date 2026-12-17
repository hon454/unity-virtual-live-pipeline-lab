"""같은 클립 프레임 하나를 joint stream 패킷과 MVN 메시지 02 데이터그램으로 함께 쓴 고정값을 만든다.

MVN 어댑터(이슈 #153)의 EditMode 테스트가 같은 프레임을 BVH 어댑터와 MVN 어댑터로 바꿔 뼈마다 결과를
비교하는 데 쓴다. 세 파일이 Assets/Tests/EditMode/Fixtures/에 생긴다.

- mvn_cross_skeleton.bytes: joint stream 뼈대 패킷(BVH 어댑터가 먼저 받는다)
- mvn_cross_frame.bytes: joint stream 프레임 패킷. 모든 관절 신뢰도 1
- mvn_cross_datagram.bytes: 같은 프레임의 MVN 데이터그램(760바이트, 분절 23개). 표본 번호는 프레임
  시퀀스와 같고, 시각은 TIME_MS다

Python 단위 테스트는 이 스크립트가 지금 만드는 바이트가 커밋된 파일과 같은지 확인한다. 송신기나 매핑을
바꿨으면 다시 만든다.

    python3 Tools/make_mvn_fixture.py
"""

import bvh_reader
import joint_stream
import mvn_udp_sender
from bvh_udp_sender import DEFAULT_CLIPS, DEFAULT_SOURCE_ID, ClipStream
from make_joint_stream_fixture import FIXTURE_DIR

SKELETON_FILE = "mvn_cross_skeleton.bytes"
FRAME_FILE = "mvn_cross_frame.bytes"
DATAGRAM_FILE = "mvn_cross_datagram.bytes"

CLIP = DEFAULT_CLIPS[0]  # dataset-1_dance-short_normal_001.bvh
FRAME_INDEX = 120
SEQUENCE = 0x01020304
T0_MICROS = 1_765_000_000_123_456
TIME_MS = 4000  # 30 fps의 120번 프레임


def build():
    stream = ClipStream(bvh_reader.load(CLIP), DEFAULT_SOURCE_ID)
    root, rotations = stream.pose(FRAME_INDEX)
    frame = joint_stream.Frame(
        source_id=DEFAULT_SOURCE_ID,
        skeleton_id=stream.skeleton.skeleton_id,
        sequence=SEQUENCE,
        t0_micros=T0_MICROS,
        root_position=root,
        rotations=rotations,
        confidences=[1.0] * len(rotations),
    )
    encoder = mvn_udp_sender.MvnEncoder([stream])
    return {
        SKELETON_FILE: joint_stream.encode_skeleton(stream.skeleton),
        FRAME_FILE: joint_stream.encode_frame(frame),
        DATAGRAM_FILE: encoder.encode(frame, TIME_MS),
    }


def main():
    FIXTURE_DIR.mkdir(parents=True, exist_ok=True)
    for name, data in build().items():
        (FIXTURE_DIR / name).write_bytes(data)
        print(f"wrote {FIXTURE_DIR / name} ({len(data)} bytes)")


if __name__ == "__main__":
    main()
