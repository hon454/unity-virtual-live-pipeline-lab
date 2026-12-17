"""송신기가 긴 클립 끝에서 짧은 클립 처음으로 넘어가는 구간을 녹화 파일 하나에 쓴다(#205 Evidence).

송신기(Playlist와 Sender)가 보내는 패킷을 그대로 담는다. 두 클립은 뼈대가 달라서 경계에서 뼈대 패킷이 한 번
더 들어간다(PlayModeTestSupport.LoadRecordingFrames가 따라간다). 시퀀스는 송신기 출력 순번이고, 긴 클립의
첫 프레임이 0이다. --root-blend를 주면 #205 전처럼 경계에서 루트 수평 위치를 잇는 녹화가 된다(전후 비교용).

    python3 Tools/make_boundary_recording.py --out Logs/boundary-cut/after.bytes
    python3 Tools/make_boundary_recording.py --root-blend --out Logs/boundary-cut/before.bytes
"""

import argparse
import struct
from pathlib import Path

import bvh_reader
import bvh_udp_sender
import joint_stream

FRAME_TIME_MICROS = 33_333
LONG, SHORT = bvh_udp_sender.DEFAULT_CLIPS[1], bvh_udp_sender.DEFAULT_CLIPS[0]


def is_frame(data):
    return joint_stream.peek_type(data) == joint_stream.TYPE_FRAME


def record(before_seconds=2.0, after_seconds=9.0, root_blend=False):
    """(녹화 바이트, 경계 다음 첫 프레임의 시퀀스)."""
    streams = [bvh_udp_sender.ClipStream(bvh_reader.load(p), bvh_udp_sender.DEFAULT_SOURCE_ID) for p in (LONG, SHORT)]
    playlist = bvh_udp_sender.Playlist(streams, root_blend=root_blend)
    boundary = streams[0].frame_count
    frame_time = streams[0].frame_time
    start = boundary - round(before_seconds / frame_time)
    end = boundary + round(after_seconds / frame_time)
    state = {"index": 0}
    packets = []

    def transport(data):
        if state["index"] >= start or not is_frame(data):
            packets.append((state["index"], data))

    sender = bvh_udp_sender.Sender(playlist, transport, t0_clock=lambda: state["index"] * FRAME_TIME_MICROS)
    for index in range(end):
        state["index"] = index
        sender.step(index * frame_time)
    # 녹화 앞의 뼈대 패킷은 구간 직전의 것 하나만 남긴다
    kept, skeleton = [], None
    for index, data in packets:
        if index < start:
            skeleton = data
            continue
        if skeleton is not None:
            kept.append(skeleton)
            skeleton = None
        kept.append(data)
    if not kept or is_frame(kept[0]):
        raise RuntimeError("recording must start with a skeleton packet")
    return b"".join(struct.pack("<H", len(p)) + p for p in kept), boundary


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--before", type=float, default=2.0, help="경계 앞 초 (기본 2)")
    parser.add_argument("--after", type=float, default=9.0, help="경계 뒤 초 (기본 9)")
    parser.add_argument("--root-blend", action="store_true", help="#205 전처럼 루트 수평 위치를 잇는다")
    args = parser.parse_args(argv)
    data, boundary = record(args.before, args.after, args.root_blend)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_bytes(data)
    print(f"{args.out}: {len(data)} bytes, boundary at sequence {boundary}")


if __name__ == "__main__":
    main()
