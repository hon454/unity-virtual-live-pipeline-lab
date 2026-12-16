"""joint stream UDP 패킷을 정해진 시간 동안 받고 수신 통계를 출력한다.

송신기(bvh_udp_sender.py)를 확인하는 스크립트다. 프레임 수, 도착 간격(받는 쪽 시계),
송신 간격(t0 차이), 시퀀스 빈칸과 순서 뒤바뀜, 뼈대 패킷 수를 센다. 같은 기기에서 받을 때는 t1 − t0(벽시계)도 출력한다.

    python3 Tools/joint_stream_receive.py --duration 10
    python3 Tools/joint_stream_receive.py --duration 10 --json   # 통계를 JSON으로
"""

import argparse
import json
import socket
import statistics
import time

import joint_stream


def percentile(values, p):
    if not values:
        return float("nan")
    ordered = sorted(values)
    k = (len(ordered) - 1) * p / 100.0
    lo = int(k)
    hi = min(lo + 1, len(ordered) - 1)
    return ordered[lo] + (ordered[hi] - ordered[lo]) * (k - lo)


def summarize(values):
    if not values:
        return None
    return {
        "mean": statistics.fmean(values),
        "stdev": statistics.pstdev(values),
        "min": min(values),
        "p50": percentile(values, 50),
        "p95": percentile(values, 95),
        "p99": percentile(values, 99),
        "max": max(values),
    }


def receive(host, port, duration):
    family = socket.AF_INET6 if ":" in host else socket.AF_INET
    sock = socket.socket(family, socket.SOCK_DGRAM)
    sock.bind((host, port))
    sock.settimeout(0.2)

    frames = 0
    skeletons = 0
    invalid = 0
    sizes = set()
    skeleton_ids = set()
    arrival = []  # 프레임 패킷 도착 시각(monotonic, 초)
    latency_ms = []  # t1 - t0, 같은 기기 벽시계
    t0_list = []  # 송신 시각, 마이크로초
    gaps = 0  # 빠진 시퀀스 수
    reordered = 0
    last_seq = None
    first_t0 = last_t0 = None

    end = time.monotonic() + duration
    while time.monotonic() < end:
        try:
            data, _ = sock.recvfrom(65535)
        except socket.timeout:
            continue
        t1 = time.time_ns() // 1000
        now = time.monotonic()
        packet = joint_stream.decode(data)
        if packet is None:
            invalid += 1
        elif isinstance(packet, joint_stream.Skeleton):
            skeletons += 1
            skeleton_ids.add(packet.skeleton_id)
        else:
            frames += 1
            sizes.add(len(data))
            arrival.append(now)
            latency_ms.append((t1 - packet.t0_micros) / 1000.0)
            t0_list.append(packet.t0_micros)
            if first_t0 is None:
                first_t0 = packet.t0_micros
            last_t0 = packet.t0_micros
            if last_seq is not None:
                delta = (packet.sequence - last_seq) & 0xFFFFFFFF
                if delta == 0 or delta > 0x7FFFFFFF:
                    reordered += 1
                    continue
                gaps += delta - 1
            last_seq = packet.sequence
    sock.close()

    intervals_ms = [(b - a) * 1000.0 for a, b in zip(arrival, arrival[1:])]
    t0_intervals_ms = [(b - a) / 1000.0 for a, b in zip(t0_list, t0_list[1:])]
    span = arrival[-1] - arrival[0] if len(arrival) > 1 else 0.0
    return {
        "duration_s": duration,
        "frames": frames,
        "skeleton_packets": skeletons,
        "skeleton_ids": sorted(f"{i:08x}" for i in skeleton_ids),
        "invalid_packets": invalid,
        "frame_packet_bytes": sorted(sizes),
        "sequence_gaps": gaps,
        "reordered": reordered,
        "receive_rate_fps": (len(arrival) - 1) / span if span > 0 else 0.0,
        "t0_span_s": (last_t0 - first_t0) / 1e6 if first_t0 is not None else 0.0,
        "interval_ms": summarize(intervals_ms),
        "t0_interval_ms": summarize(t0_intervals_ms),
        "t1_minus_t0_ms": summarize(latency_ms),
    }


def print_report(stats):
    print(f"duration          {stats['duration_s']:.1f} s")
    print(f"frames            {stats['frames']}  ({stats['receive_rate_fps']:.3f} fps)")
    print(f"skeleton packets  {stats['skeleton_packets']}  ids {', '.join(stats['skeleton_ids'])}")
    print(f"invalid packets   {stats['invalid_packets']}")
    print(f"frame bytes       {stats['frame_packet_bytes']}")
    print(f"sequence gaps     {stats['sequence_gaps']}  reordered {stats['reordered']}")
    rows = (
        ("interval_ms", "arrival gap ms"),
        ("t0_interval_ms", "t0 gap ms"),
        ("t1_minus_t0_ms", "t1-t0 ms"),
    )
    for key, label in rows:
        s = stats[key]
        if s:
            print(
                f"{label:<17} mean {s['mean']:.3f}  stdev {s['stdev']:.3f}  min {s['min']:.3f}  "
                f"p50 {s['p50']:.3f}  p95 {s['p95']:.3f}  p99 {s['p99']:.3f}  max {s['max']:.3f}"
            )


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--host", default="127.0.0.1", help="받을 주소 (기본 127.0.0.1)")
    parser.add_argument("--port", type=int, default=joint_stream.DEFAULT_PORT)
    parser.add_argument("--duration", type=float, default=10.0, help="받을 시간, 초 (기본 10)")
    parser.add_argument("--json", action="store_true", help="통계를 JSON으로 출력한다")
    args = parser.parse_args(argv)
    stats = receive(args.host, args.port, args.duration)
    if args.json:
        print(json.dumps(stats, indent=2))
    else:
        print_report(stats)


if __name__ == "__main__":
    main()
