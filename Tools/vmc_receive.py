"""VMC OSC 데이터그램을 정해진 시간 동안 받아 풀어 보이고 수신 통계를 출력한다.

송신기(vmc_udp_sender.py)를 확인하는 스크립트다. 데이터그램 수, 크기, 주소별 메시지 수, 뼈 이름 수,
/VMC/Ext/T 간격을 출력한다.

    python3 Tools/vmc_receive.py --duration 10
    python3 Tools/vmc_receive.py --duration 10 --bones     # 첫 프레임의 뼈도
"""

import argparse
import collections
import socket
import time

import vmc_osc
import vmc_udp_sender


def format_message(address, args):
    shown = ", ".join(f"{a:.4f}" if isinstance(a, float) else repr(a) for a in args)
    return f"  {address} ({shown})"


def receive(host, port, duration, show_bones):
    family = socket.AF_INET6 if ":" in host else socket.AF_INET
    sock = socket.socket(family, socket.SOCK_DGRAM)
    sock.bind((host, port))
    sock.settimeout(0.2)
    count = invalid = 0
    sizes = collections.Counter()
    addresses = collections.Counter()
    bone_names = set()
    bones_per_frame = collections.Counter()
    frame_bones = None
    times = []
    shown = 0
    end = time.monotonic() + duration
    while time.monotonic() < end:
        try:
            data, _ = sock.recvfrom(65535)
        except socket.timeout:
            continue
        messages = vmc_osc.decode(data)
        if messages is None:
            invalid += 1
            continue
        count += 1
        sizes[len(data)] += 1
        for address, args in messages:
            addresses[address] += 1
            if address == vmc_udp_sender.ADDRESS_TIME and args:
                if frame_bones is not None:
                    bones_per_frame[frame_bones] += 1
                frame_bones = 0
                times.append(args[0])
            elif address == vmc_udp_sender.ADDRESS_BONE and args:
                bone_names.add(args[0])
                if frame_bones is not None:
                    frame_bones += 1
            if show_bones and len(times) == 1:
                print(format_message(address, args))
                shown += 1
    sock.close()
    if frame_bones is not None:
        bones_per_frame[frame_bones] += 1
    print(f"datagrams {count}  invalid {invalid}  max size {max(sizes) if sizes else 0} bytes")
    for size, n in sorted(sizes.items(), reverse=True):
        print(f"  {size} bytes: {n}")
    for address, n in sorted(addresses.items()):
        print(f"  {address}: {n}")
    print(f"bone names {len(bone_names)}  bones per frame "
          + ", ".join(f"{k}: {v}" for k, v in sorted(bones_per_frame.items(), reverse=True)))
    if len(times) > 1:
        steps = [b - a for a, b in zip(times, times[1:])]
        print(f"frames {len(times)}  time span {times[-1] - times[0]:.3f} s  "
              f"step min {min(steps) * 1000:.1f} max {max(steps) * 1000:.1f} ms")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--host", default="127.0.0.1", help="받을 주소 (기본 127.0.0.1)")
    parser.add_argument("--port", type=int, default=vmc_udp_sender.DEFAULT_PORT)
    parser.add_argument("--duration", type=float, default=10.0, help="받을 시간, 초 (기본 10)")
    parser.add_argument("--bones", action="store_true", help="첫 프레임의 메시지를 모두 보인다")
    args = parser.parse_args(argv)
    receive(args.host, args.port, args.duration, args.bones)


if __name__ == "__main__":
    main()
