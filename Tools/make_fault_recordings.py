"""결함 비교(measurement.md "결함 비교")에 쓰는 녹화 파일을 결함 종류마다 하나씩 쓴다.

송신기(Playlist와 결함 단계)가 보내는 프레임을 그대로 녹화 파일(make_retarget_recording.py와
같은 형식)로 묶는다. 실시간 송신기와 같은 코드가 프레임을 만들되, t0은 시퀀스 × 1/30초로 둬서
몇 번을 돌려도 같은 파일이 나온다. 시퀀스는 송신기의 출력 순번이라, 결함이 없는 녹화(none)의 같은
시퀀스가 그 프레임의 원본이다.

결함 종류:
    none       결함 없음. 비교의 원본이다
    dropout    끊김만
    occlusion  가림만
    jitter     떨림만
    mixed      셋 다

결함 단계는 종류마다 자기 난수열을 쓰므로(sender_faults.py), 같은 시드면 mixed의 끊김·가림·떨림
위치는 각각 dropout, occlusion, jitter의 위치와 같다.

파일마다 결함 로그(sender_faults.FaultLog 형식, JSON 줄)도 같은 이름의 .faults.jsonl로 쓴다.
비교 테스트는 이 로그로 "결함에서 돌아오는 순간"을 찾는다. 구간과 옵션은 manifest.json에 쓴다.

    python3 Tools/make_fault_recordings.py --out-dir Logs/cleanup-compare
"""

import argparse
import json
import struct
from pathlib import Path

import bvh_udp_sender
import joint_stream
import sender_faults

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_CLIP = ROOT / "MotionData" / "BandaiNamco" / "dataset-1_dance-short_normal_001.bvh"
FRAME_TIME_MICROS = 33_333

KINDS = ("none", "dropout", "occlusion", "jitter", "mixed")

# 기본 결함. #64, #65, #76, #77의 기록과 같은 세기다. 시드 24에서 시퀀스 2450~3249(약 26.7초)는
# 결함 없이 시작하고 끝나며, 그 안에 끊김 1개(2575~2604), 가림 2개(2640~2684, 3100~3144),
# 떨림 구간 4개(2676~2735, 3018~3077, 3089~3148, 3185~3244)가 든다. 끊김과 가림은 #64, #76의 기록과 같은 구간이다.
DEFAULT_SEED = 24
DEFAULT_DROPOUT = "0.05:1.0"
DEFAULT_OCCLUSION = "left-arm:0.15:1.5"
DEFAULT_JITTER = "all:3:0.3:2.0"
DEFAULT_START = 2450
DEFAULT_COUNT = 800


def fault_options(kind, dropout, occlusion, jitter):
    """종류 → (dropout, occlusions, jitters). sender_faults.build_stages의 인자다."""
    if kind not in KINDS:
        raise ValueError(f"unknown fault kind {kind!r}")
    use = {
        "none": (),
        "dropout": ("dropout",),
        "occlusion": ("occlusion",),
        "jitter": ("jitter",),
        "mixed": ("dropout", "occlusion", "jitter"),
    }[kind]
    return (
        sender_faults.parse_dropout(dropout) if "dropout" in use else None,
        [sender_faults.parse_occlusion(occlusion)] if "occlusion" in use else [],
        [sender_faults.parse_jitter(jitter)] if "jitter" in use else [],
    )


def record(clip, kind, seed, start, count, dropout=DEFAULT_DROPOUT, occlusion=DEFAULT_OCCLUSION,
           jitter=DEFAULT_JITTER):
    """송신기 출력의 시퀀스 start..start+count-1을 녹화 파일 바이트와 결함 로그 줄로 돌려준다."""
    if start < 0 or count <= 0:
        raise ValueError("start must be >= 0 and count > 0")
    playlist = bvh_udp_sender.build_playlist([Path(clip)], bvh_udp_sender.DEFAULT_SOURCE_ID)
    skeletons = {s.skeleton.skeleton_id: [j.name for j in s.skeleton.joints] for s in playlist.streams}
    frame_interval = playlist.streams[0].frame_time
    state = {"index": 0}
    lines = []
    log = sender_faults.FaultLog(lines.append, lambda: state["index"] * FRAME_TIME_MICROS)
    drop, occlusions, jitters = fault_options(kind, dropout, occlusion, jitter)
    stages = sender_faults.build_stages(drop, occlusions, seed, frame_interval, skeletons, log=log,
                                        jitters=jitters)
    log.config(seed, stages)

    skeleton = joint_stream.encode_skeleton(playlist.current.skeleton)
    packets = []

    def transport(data):
        if data == skeleton:
            return
        if start <= state["index"]:
            packets.append(data)

    sender = bvh_udp_sender.Sender(playlist, transport, stages=stages,
                                   t0_clock=lambda: state["index"] * FRAME_TIME_MICROS)
    for index in range(start + count):
        state["index"] = index
        sender.step(index * frame_interval)
    log.close()

    data = b"".join(struct.pack("<H", len(p)) + p for p in [skeleton] + packets)
    faults = [line for line in lines if json.loads(line).get("type") == "config"
              or _overlaps(json.loads(line), start, start + count - 1)]
    return data, faults, len(packets)


def _overlaps(record, first, last):
    return record["last_sequence"] >= first and record["first_sequence"] <= last


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--clip", type=Path, default=DEFAULT_CLIP)
    parser.add_argument("--out-dir", type=Path, default=ROOT / "Logs" / "cleanup-compare")
    parser.add_argument("--seed", type=int, default=DEFAULT_SEED)
    parser.add_argument("--start", type=int, default=DEFAULT_START, help="첫 시퀀스(송신기 출력 순번)")
    parser.add_argument("--count", type=int, default=DEFAULT_COUNT, help="시퀀스 수(30 fps)")
    parser.add_argument("--fault-dropout", default=DEFAULT_DROPOUT, metavar="RATE:SECONDS")
    parser.add_argument("--fault-occlusion", default=DEFAULT_OCCLUSION, metavar="GROUP:RATE:SECONDS")
    parser.add_argument("--fault-jitter", default=DEFAULT_JITTER, metavar="GROUP:DEGREES[:RATE:SECONDS]")
    parser.add_argument("--label", default="", help="실행 라벨(measurement.md \"조건과 라벨\"). 표 머리에 적힌다")
    parser.add_argument("--kinds", nargs="+", default=list(KINDS), choices=KINDS)
    args = parser.parse_args(argv)

    args.out_dir.mkdir(parents=True, exist_ok=True)
    manifest = {
        "clip": Path(args.clip).name, "seed": args.seed, "start": args.start, "count": args.count,
        "frame_time_micros": FRAME_TIME_MICROS, "kinds": list(args.kinds),
        "dropout": args.fault_dropout, "occlusion": args.fault_occlusion, "jitter": args.fault_jitter, "label": args.label,
    }
    (args.out_dir / "manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
                                                encoding="utf-8")
    for kind in args.kinds:
        data, faults, frames = record(args.clip, kind, args.seed, args.start, args.count,
                                      args.fault_dropout, args.fault_occlusion, args.fault_jitter)
        (args.out_dir / f"{kind}.bytes").write_bytes(data)
        (args.out_dir / f"{kind}.faults.jsonl").write_text("\n".join(faults) + "\n", encoding="utf-8")
        segments = [json.loads(f) for f in faults[1:]]
        summary = ", ".join(f"{s['kind']} {s['first_sequence']}~{s['last_sequence']}" for s in segments) or "결함 없음"
        print(f"{kind}: {frames} frames, seq {args.start}..{args.start + args.count - 1} ({summary})")


if __name__ == "__main__":
    main()
