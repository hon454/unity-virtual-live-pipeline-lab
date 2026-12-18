"""외부 VMC 도구가 보내는 것을 받아 1초마다 기록한다(이슈 #161).

VMC Performer 역할의 도구가 무엇을 어떻게 보내는지 무대에 넣기 전에 본다. 1초마다 한 줄(JSON)을
Logs/vmc-tool-<날짜-시각>.jsonl에 쓰고 터미널에도 짧게 찍는다. 끝나면(Ctrl+C나 --duration) 전체 요약 한 줄을
더 쓴다. 한 줄에 담는 것:

- 받은 데이터그램 수와 크기(최소, 평균, 최대 바이트), 번들인 것의 수, 읽지 못한 것의 수
- 프레임 수와 프레임 간격(도착 시각 기준, ms). 프레임은 무대 어댑터처럼 묶는다: /VMC/Ext/T 값이 같으면 같은
  프레임, T가 없으면 앞 데이터그램과 2 ms 안에 온 것을 같은 프레임으로 본다.
- /VMC/Ext/T 간격(보낸 쪽 시계, ms)과 T 유무
- 프레임마다 Bone/Pos 뼈 수의 분포, 처음 보이는 뼈 이름(새로 나타날 때마다), 이 초의 뼈 이름 수
- 주소별 메시지 수(/VMC/Ext/... 목록과 개수)와 주소별 형식 태그
- Root/Pos의 마지막 값(이름, 위치 3, 회전 4, 남은 인자 수)
- 몇 뼈(Hips, 위팔, 아래팔, Head)의 마지막 회전(x y z w)과 identity에서 떨어진 각도(도). 무대 어댑터는 도구의 송신 모델이
  T자세에서 모든 뼈가 identity라고 가정한다(ARCHITECTURE.md "VMC 어댑터"). 사람이 T자세일 때 위팔이 0°에 가까우면
  가정이 맞고, 수십 도면 기준 자세가 어긋난다.

무대와 같은 포트를 함께 열 수 없다. 두 가지 쓰는 법이 있다.

    # 1) 먼저 기록만 한다. 무대는 띄우지 않는다
    python3 Tools/vmc_tool_log.py --duration 30
    # 2) 기록하면서 무대로 넘긴다. 도구 → 39539(이 스크립트) → 39541(무대)
    python3 Tools/vmc_tool_log.py --forward 127.0.0.1:39541
    python3 Tools/run_demo.py --input vmc --external --port 39541

OSC 읽기는 Tools/vmc_osc.py보다 너그럽다: 모르는 형식 태그가 있으면 그 메시지의 주소와 태그만 남기고 인자를
버리며, 번들의 다른 메시지는 그대로 센다. 표준 라이브러리만 쓴다.
"""

import argparse
import collections
import json
import math
import signal
import socket
import struct
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_PORT = 39539  # VMC Marionette가 받는 기본 포트, VmcUdpMotionSource.DefaultPort
ADDRESS_TIME = "/VMC/Ext/T"
ADDRESS_ROOT = "/VMC/Ext/Root/Pos"
ADDRESS_BONE = "/VMC/Ext/Bone/Pos"
IDLE = 0.005  # 초. 받는 쪽이 이만큼 조용하면 기록을 쓴다(POSE_WINDOW보다 길다)
LATE = 0.5  # 초. 쉬지 않고 와도 구간 끝에서 이만큼 지나면 쓴다
POSE_WINDOW = 0.002  # 초. VmcPoseState.PoseWindow와 같다: T가 없을 때 이 안에 온 데이터그램은 같은 프레임
FRESH_WINDOW = 0.1  # 초. VmcPoseState.FreshWindow와 같다: 같은 T는 첫 데이터그램에서 이만큼까지만 묶는다
KEY_BONES = ("Hips", "LeftUpperArm", "RightUpperArm", "LeftLowerArm", "RightLowerArm", "Head")
BUNDLE_TAG = b"#bundle\x00"
MAX_DEPTH = 8


# OSC 읽기 ---------------------------------------------------------------------------------------------

def _string(data, offset):
    end = data.find(b"\x00", offset)
    if end < 0:
        return None, offset
    try:
        text = data[offset:end].decode("utf-8")
    except UnicodeDecodeError:
        return None, offset
    return text, (end + 4) & ~3


def _args(data, offset, tags):
    """형식 태그대로 인자를 읽는다. 모르는 태그나 길이가 맞지 않으면 None."""
    args = []
    for tag in tags:
        if tag in "if":
            if offset + 4 > len(data):
                return None
            args.append(struct.unpack_from(">i" if tag == "i" else ">f", data, offset)[0])
            offset += 4
        elif tag in "hdt":
            if offset + 8 > len(data):
                return None
            args.append(struct.unpack_from({"h": ">q", "d": ">d", "t": ">Q"}[tag], data, offset)[0])
            offset += 8
        elif tag in "sS":
            text, offset = _string(data, offset)
            if text is None:
                return None
            args.append(text)
        elif tag == "b":
            if offset + 4 > len(data):
                return None
            (size,) = struct.unpack_from(">i", data, offset)
            offset += 4
            if size < 0 or offset + size > len(data):
                return None
            args.append(bytes(data[offset:offset + size]))
            offset += (size + 3) & ~3
        elif tag in "TFNI":
            args.append({"T": True, "F": False, "N": None, "I": float("inf")}[tag])
        else:
            return None
    return tuple(args) if offset == len(data) else None


def walk(data, depth=0):
    """패킷 하나 → (메시지 목록, 번들인지). 메시지는 (주소, 태그, 인자 또는 None). 읽지 못하면 (None, 번들인지)."""
    if data.startswith(b"#"):
        if depth >= MAX_DEPTH or not data.startswith(BUNDLE_TAG) or len(data) < 16:
            return None, True
        out = []
        offset = 16
        while offset < len(data):
            if offset + 4 > len(data):
                return (out or None), True
            (size,) = struct.unpack_from(">i", data, offset)
            offset += 4
            if size <= 0 or size % 4 or offset + size > len(data):
                return (out or None), True  # 앞 원소는 살린다(무대 어댑터와 같다)
            inner, _ = walk(data[offset:offset + size], depth + 1)
            if inner:
                out.extend(inner)
            offset += size
        return out, True
    address, offset = _string(data, 0)
    if not address or not address.startswith("/"):
        return None, False
    tags, offset = _string(data, offset)
    if tags is None or not tags.startswith(","):
        return [(address, "", None)], False
    return [(address, tags[1:], _args(data, offset, tags[1:]))], False


# 기록 -------------------------------------------------------------------------------------------------

def angle_from_identity(q):
    """쿼터니언(x, y, z, w)이 identity에서 떨어진 각도(도). 크기가 0이면 None."""
    norm = math.sqrt(sum(v * v for v in q))
    if not norm or not math.isfinite(norm):
        return None
    w = min(1.0, abs(q[3]) / norm)
    return round(math.degrees(2 * math.acos(w)), 1)


def _stats(values, scale=1.0, digits=1):
    if not values:
        return None
    return {"min": round(min(values) * scale, digits), "mean": round(sum(values) / len(values) * scale, digits),
            "max": round(max(values) * scale, digits), "n": len(values)}


class VmcLog:
    """데이터그램을 받아 쌓고, flush()가 그 구간의 기록(dict)을 돌려준다. 소켓 없이 시험할 수 있다."""

    def __init__(self, start=None):
        self.start = start  # 기록의 0초. None이면 첫 데이터그램
        self.known_bones = set()
        self.total = self._totals()
        self._reset()
        # 프레임 묶기 상태(구간을 넘어 이어진다)
        self._last_arrival = None
        self._frame_t = None
        self._frame_start = None
        self._frame_bones = None

    @staticmethod
    def _totals():
        return {"datagrams": 0, "invalid": 0, "frames": 0, "sizes": [], "frame_steps": [], "t_steps": [],
                "addresses": collections.Counter(), "tags": {}, "bones_per_frame": collections.Counter(),
                "has_t": False, "root": None, "key_bones": {}}

    def _reset(self):
        self.window = {"datagrams": 0, "invalid": 0, "bundles": 0, "unreadable_messages": 0, "frames": 0,
                       "sizes": [], "frame_steps": [], "t_steps": [], "addresses": collections.Counter(),
                       "tags": {}, "bones_per_frame": collections.Counter(), "bone_names": set(),
                       "new_bones": [], "has_t": False, "root": None, "key_bones": {}}

    def _close_frame(self):
        if self._frame_bones is not None:
            n = len(self._frame_bones)
            self.window["bones_per_frame"][n] += 1
            self.total["bones_per_frame"][n] += 1
        self._frame_bones = None

    def add(self, data, now):
        """데이터그램 하나. now는 도착 시각(초, 단조 시계)."""
        if self.start is None:
            self.start = now
        w, t = self.window, self.total
        messages, bundle = walk(data)
        w["sizes"].append(len(data))
        t["sizes"].append(len(data))
        if bundle:
            w["bundles"] += 1
        if messages is None:
            w["invalid"] += 1
            t["invalid"] += 1
            self._last_arrival = now
            return
        w["datagrams"] += 1
        t["datagrams"] += 1
        sent_time = None
        for address, tags, args in messages:
            w["addresses"][address] += 1
            t["addresses"][address] += 1
            w["tags"].setdefault(address, tags)
            t["tags"].setdefault(address, tags)
            if args is None:
                w["unreadable_messages"] += 1
                continue
            if address == ADDRESS_TIME and args and isinstance(args[0], float):
                sent_time = args[0]
        # 프레임 묶기: 같은 T(처음부터 FRESH_WINDOW 안), 아니면 T 없이 앞 데이터그램과 POSE_WINDOW 안
        same = False
        if self._frame_bones is not None:
            if sent_time is not None and sent_time == self._frame_t and now - self._frame_start <= FRESH_WINDOW:
                same = True
            elif sent_time is None and self._last_arrival is not None and now - self._last_arrival <= POSE_WINDOW:
                same = True
        if not same:
            self._close_frame()
            if self._frame_start is not None:
                step = now - self._frame_start
                w["frame_steps"].append(step)
                t["frame_steps"].append(step)
            if sent_time is not None and self._frame_t is not None:
                w["t_steps"].append(sent_time - self._frame_t)
                t["t_steps"].append(sent_time - self._frame_t)
            self._frame_start = now
            self._frame_bones = set()
            w["frames"] += 1
            t["frames"] += 1
            if sent_time is not None:
                self._frame_t = sent_time
        if sent_time is not None:
            w["has_t"] = t["has_t"] = True
        for address, _, args in messages:
            if args is None:
                continue
            if address == ADDRESS_BONE and args and isinstance(args[0], str):
                name = args[0]
                self._frame_bones.add(name)
                w["bone_names"].add(name)
                if name not in self.known_bones:
                    self.known_bones.add(name)
                    w["new_bones"].append(name)
                if name in KEY_BONES and len(args) >= 8 and all(isinstance(a, float) for a in args[4:8]):
                    rotation = [round(a, 4) for a in args[4:8]]
                    w["key_bones"][name] = t["key_bones"][name] = {
                        "rotation": rotation, "degrees_from_identity": angle_from_identity(rotation)}
            elif address == ADDRESS_ROOT:
                root = {"name": args[0] if args and isinstance(args[0], str) else None,
                        "values": [round(a, 4) if isinstance(a, float) else a for a in args[1:8]],
                        "extra_args": max(0, len(args) - 8)}
                w["root"] = t["root"] = root
        self._last_arrival = now

    def flush(self, now):
        """이 구간의 기록을 돌려주고 새 구간을 시작한다."""
        w = self.window
        record = {
            "t": round(now - self.start, 3) if self.start is not None else 0.0,
            "datagrams": w["datagrams"], "invalid": w["invalid"], "bundles": w["bundles"],
            "bytes": _stats(w["sizes"], digits=1),
            "frames": w["frames"], "frame_interval_ms": _stats(w["frame_steps"], 1000.0),
            "has_t": w["has_t"], "t_step_ms": _stats(w["t_steps"], 1000.0),
            "bones_per_frame": {str(k): v for k, v in sorted(w["bones_per_frame"].items(), reverse=True)},
            "bone_names": len(w["bone_names"]), "new_bones": w["new_bones"],
            "addresses": dict(sorted(w["addresses"].items())),
            "tags": dict(sorted(w["tags"].items())),
            "unreadable_messages": w["unreadable_messages"],
            "root_pos": w["root"],
            "key_bones": {n: w["key_bones"][n] for n in KEY_BONES if n in w["key_bones"]},
        }
        self._reset()
        return record

    def summary(self, now):
        """전체 요약. 아직 닫지 않은 프레임도 센다."""
        self._close_frame()
        t = self.total
        return {
            "summary": True, "seconds": round(now - self.start, 3) if self.start is not None else 0.0,
            "datagrams": t["datagrams"], "invalid": t["invalid"], "bytes": _stats(t["sizes"]),
            "frames": t["frames"], "frame_interval_ms": _stats(t["frame_steps"], 1000.0),
            "has_t": t["has_t"], "t_step_ms": _stats(t["t_steps"], 1000.0),
            "bones_per_frame": {str(k): v for k, v in sorted(t["bones_per_frame"].items(), reverse=True)},
            "bone_names": sorted(self.known_bones),
            "addresses": dict(sorted(t["addresses"].items())),
            "tags": dict(sorted(t["tags"].items())),
            "root_pos": t["root"],
            "key_bones": {n: t["key_bones"][n] for n in KEY_BONES if n in t["key_bones"]},
        }


def short_line(record):
    """터미널에 찍는 한 줄."""
    head = f"{record['t']:7.1f}s  "
    if not record["datagrams"] and not record["invalid"]:
        return head + "받은 것 없음"
    parts = [f"데이터그램 {record['datagrams']}"]
    if record["invalid"]:
        parts.append(f"읽지 못함 {record['invalid']}")
    size = record["bytes"]
    parts.append(f"크기 {size['min']:.0f}~{size['max']:.0f}B")
    parts.append(f"프레임 {record['frames']}")
    if record["frame_interval_ms"]:
        parts.append(f"간격 평균 {record['frame_interval_ms']['mean']:.1f} ms")
    parts.append(f"T {'있음' if record['has_t'] else '없음'}")
    parts.append(f"Root {'있음' if record['root_pos'] else '없음'}")
    bones = ", ".join(f"{k}뼈 {v}" for k, v in record["bones_per_frame"].items())
    parts.append(f"프레임당 {bones or '-'}")
    others = [a for a in record["addresses"] if a not in (ADDRESS_BONE, ADDRESS_ROOT, ADDRESS_TIME)]
    parts.append(f"그 밖 주소 {len(others)}종")
    arms = [record["key_bones"].get(n, {}).get("degrees_from_identity") for n in ("LeftUpperArm", "RightUpperArm")]
    if any(a is not None for a in arms):
        parts.append("위팔 L/R " + "/".join("-" if a is None else f"{a:.0f}°" for a in arms))
    return head + "  ".join(parts)


# 실행 -------------------------------------------------------------------------------------------------

def parse_target(text):
    host, _, port = text.rpartition(":")
    if not host or not port.isdigit() or not 1 <= int(port) <= 65535:
        raise argparse.ArgumentTypeError(f"HOST:PORT로 준다: {text!r}")
    return host, int(port)


def default_log_path(now=None):
    return ROOT / "Logs" / time.strftime("vmc-tool-%Y%m%d-%H%M%S.jsonl", time.localtime(now))


def _interrupt(signum, _frame):
    raise KeyboardInterrupt


def run(host, port, duration, log_path, forward=None, interval=1.0, out=print, clock=time.monotonic):
    family = socket.AF_INET6 if ":" in host else socket.AF_INET
    sock = socket.socket(family, socket.SOCK_DGRAM)
    try:
        sock.bind((host, port))
    except OSError as e:
        raise SystemExit(f"{host}:{port}을 열지 못했다({e}). 무대나 다른 받는 스크립트가 이 포트를 쓰는지 "
                         f"`lsof -nP -iUDP:{port}`로 본다.")
    # 기록을 쓰는 동안 읽지 못한 데이터그램은 늦게 찍혀 한 프레임이 둘로 나뉜다. 그래서 받는 쪽이 IDLE초 조용할 때
    # (한 프레임의 번들이 다 온 뒤) 기록을 쓴다. 쉬지 않고 오면 구간 끝에서 LATE초 지나 그냥 쓴다.
    sock.settimeout(IDLE)
    relay = None
    if forward is not None:
        relay = socket.socket(socket.AF_INET6 if ":" in forward[0] else socket.AF_INET, socket.SOCK_DGRAM)
    log_path = Path(log_path)
    log_path.parent.mkdir(parents=True, exist_ok=True)
    start = clock()
    log = VmcLog(start)
    out(f"{host}:{port}에서 받는다{' → ' + forward[0] + ':' + str(forward[1]) + '로 넘긴다' if forward else ''}. "
        f"기록 {log_path}. Ctrl+C로 끝낸다.")
    next_flush = start + interval
    end = None if not duration else start + duration
    with open(log_path, "w", encoding="utf-8") as f:
        try:
            while end is None or clock() < end:
                try:
                    data, _ = sock.recvfrom(65535)
                    now = clock()
                    log.add(data, now)
                    if relay is not None:
                        try:
                            relay.sendto(data, forward)
                        except OSError:
                            pass  # 받는 쪽(무대)이 아직 없으면 ICMP 거절이 올 수 있다. 기록은 계속한다
                    if now < next_flush + LATE:
                        continue
                except socket.timeout:
                    now = clock()
                if now >= next_flush:
                    record = log.flush(now)
                    f.write(json.dumps(record, ensure_ascii=False) + "\n")
                    f.flush()
                    out(short_line(record))
                    if record["new_bones"]:
                        out(f"         새 뼈 이름 {len(record['new_bones'])}개: {', '.join(record['new_bones'])}")
                    next_flush += interval
        except KeyboardInterrupt:
            pass
        finally:
            sock.close()
            if relay is not None:
                relay.close()
            summary = log.summary(clock())
            f.write(json.dumps(summary, ensure_ascii=False) + "\n")
    out(f"요약: 데이터그램 {summary['datagrams']}, 프레임 {summary['frames']}, 뼈 이름 {len(summary['bone_names'])}, "
        f"T {'있음' if summary['has_t'] else '없음'}, Root/Pos {'있음' if summary['root_pos'] else '없음'}")
    for address, n in summary["addresses"].items():
        out(f"  {address} ({summary['tags'].get(address, '')}): {n}")
    out(f"기록: {log_path}")
    return summary


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--host", default="127.0.0.1",
                        help="받을 주소 (기본 127.0.0.1. 도구가 맥의 네트워크 주소로 보내면 0.0.0.0)")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT, help=f"받을 포트 (기본 {DEFAULT_PORT})")
    parser.add_argument("--duration", type=float, default=0, help="받을 시간, 초 (기본 0 = Ctrl+C까지)")
    parser.add_argument("--forward", type=parse_target, metavar="HOST:PORT",
                        help="받은 데이터그램을 그대로 이 주소로 넘긴다 (예: 127.0.0.1:39541, 무대를 그 포트로 띄운다)")
    parser.add_argument("--log", help="기록 파일 (기본 Logs/vmc-tool-<날짜-시각>.jsonl)")
    parser.add_argument("--interval", type=float, default=1.0, help="기록 간격, 초 (기본 1)")
    args = parser.parse_args(argv)
    if args.forward and args.forward[1] == args.port and args.forward[0] in ("127.0.0.1", "0.0.0.0", args.host):
        parser.error("--forward 포트가 받는 포트와 같다. 무대를 다른 포트(예: 39541)로 띄운다")
    # Ctrl+C, 창 닫기, kill 모두 요약을 쓰고 끝낸다. 백그라운드로 띄워 SIGINT가 무시된 채 물려받아도 그렇다.
    for sig in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
        signal.signal(sig, _interrupt)
    try:
        sys.stdout.reconfigure(line_buffering=True)
    except (AttributeError, ValueError):
        pass
    run(args.host, args.port, args.duration, args.log or default_log_path(), args.forward, args.interval)


if __name__ == "__main__":
    main()
