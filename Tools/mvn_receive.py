"""MVN 메시지 02 데이터그램을 정해진 시간 동안 받아 헤더를 풀어 보이고 수신 통계를 출력한다.

송신기(mvn_udp_sender.py)를 확인하는 스크립트다. 처음 몇 개의 헤더, 데이터그램 수, 크기, 항목 수,
표본 번호 빈칸, 시각 간격을 출력한다.

    python3 Tools/mvn_receive.py --duration 10
    python3 Tools/mvn_receive.py --duration 10 --headers 5 --segments   # 첫 데이터그램의 분절도
"""

import argparse
import collections
import socket
import time

import mvn_stream


def format_header(d):
    return (f"sample {d.sample_counter:>6}  datagram 0x{d.datagram_counter:02x}  items {len(d.segments):>2}  "
            f"time {d.time_ms:>7} ms  character {d.character_id}  body {d.body_segments}  "
            f"props {d.props}  fingers {d.fingers}  payload {d.payload_size}")


def format_segment(s):
    name = mvn_stream.SEGMENT_NAMES[s.segment_id - 1] if 1 <= s.segment_id <= 23 else "?"
    p = ", ".join(f"{v:8.2f}" for v in s.position)
    q = ", ".join(f"{v:7.4f}" for v in s.orientation)
    return f"  {s.segment_id:>2} {name:<14} pos ({p})  q ({q})"


def receive(host, port, duration, headers, show_segments):
    family = socket.AF_INET6 if ":" in host else socket.AF_INET
    sock = socket.socket(family, socket.SOCK_DGRAM)
    sock.bind((host, port))
    sock.settimeout(0.2)
    count = invalid = gaps = 0
    sizes = collections.Counter()
    last_sample = None
    times = []
    end = time.monotonic() + duration
    while time.monotonic() < end:
        try:
            data, _ = sock.recvfrom(65535)
        except socket.timeout:
            continue
        d = mvn_stream.decode(data)
        if d is None:
            invalid += 1
            continue
        if count < headers:
            print(format_header(d))
            if show_segments and count == 0:
                for s in d.segments:
                    print(format_segment(s))
        count += 1
        sizes[(len(data), len(d.segments))] += 1
        if last_sample is not None:
            gaps += max(0, ((d.sample_counter - last_sample) & 0xFFFFFFFF) - 1)
        last_sample = d.sample_counter
        times.append(d.time_ms)
    sock.close()
    print(f"datagrams {count}  invalid {invalid}  sample gaps {gaps}")
    for (size, items), n in sorted(sizes.items(), reverse=True):
        print(f"  {size} bytes, {items} segments: {n}")
    if len(times) > 1:
        steps = [b - a for a, b in zip(times, times[1:])]
        print(f"time span {times[-1] - times[0]} ms  step min {min(steps)} max {max(steps)} ms")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--host", default="127.0.0.1", help="받을 주소 (기본 127.0.0.1)")
    parser.add_argument("--port", type=int, default=mvn_stream.DEFAULT_PORT)
    parser.add_argument("--duration", type=float, default=10.0, help="받을 시간, 초 (기본 10)")
    parser.add_argument("--headers", type=int, default=5, help="풀어 보일 헤더 수 (기본 5)")
    parser.add_argument("--segments", action="store_true", help="첫 데이터그램의 분절도 보인다")
    args = parser.parse_args(argv)
    receive(args.host, args.port, args.duration, args.headers, args.segments)


if __name__ == "__main__":
    main()
