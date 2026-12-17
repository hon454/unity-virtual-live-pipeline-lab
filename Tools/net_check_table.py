"""흔들림 확인(이슈 #189)의 프리셋별 표를 만든다. 사람이 net_impair.py로 프리셋을 바꿔 가며 역할 세션을 돌린 뒤에 쓴다.

    python3 Tools/net_check_table.py --label m4-net-check-1
    python3 Tools/net_check_table.py --log Logs/net-director.csv --marks Logs/net-impair-marks.csv --settle 5 --length 30

- 입력 1: 디렉터의 원격 수치 로그(Logs/net-director.csv, run_demo.py --role-session이 디렉터에 --net-log로
  넘긴다). 1초 창마다 한 줄이고 열은 NetCheckLog.Header다. wall_time은 창이 끝난 때의 Unix 초다.
- 입력 2: net_impair.py on·off가 남긴 표시(Logs/net-impair-marks.csv: wall_time, action, preset).
- 구간: 로그가 덮는 시간 안의 `on <프리셋>` 표시마다 하나. 표시 뒤 --settle초(기본 5)는 버퍼가 새 길에
  맞추는 시간이라 빼고, 다음 표시(on이나 off)까지, --length를 주면 그 초까지만 쓴다. 창이 구간 안에 다 들어간
  줄만 센다. 같은 프리셋을 두 번 걸었으면 줄이 둘이다.
- 값: 원격 지연(오퍼레이터 t1 → 원격 t4, measurement.md "원격 지연")의 평균은 표본 수로 가중하고 최대는 창
  최대의 최대다. 받음·버림·늦음·순서 바뀜은 창 값의 합이다. 잃음은 건너뛴 시퀀스 − 순서 바뀜(0 아래면 0)으로
  어림한 값이다(늦게 온 패킷도 순서 바뀜으로 세므로 낮게 잡힐 수 있다). 버퍼 깊이 평균은 프레임 수로 가중하고
  최대는 최대다. 끊긴 프레임은 입력이 Stalled였던 Unity 프레임 수이고, 그런 창의 위치(구간 시작부터 초)를
  "튄 곳 후보"로 적는다. 재생 지연·전송 바닥·재생 지연 실제(lag)는 구간 안 창 끝 값의 중앙값이다.
- "눈에 띄게 튄 곳" 칸은 비워 둔다. 화면을 본 사람이 채운다.
- 결과: --out-dir(기본 Logs/net-check)의 results.md와 results.csv. 표를 출력도 한다.
"""

import argparse
import csv
import math
import platform
import statistics
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import net_impair

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_LOG = ROOT / "Logs" / "net-director.csv"
DEFAULT_MARKS = net_impair.MARKS_FILE
DEFAULT_OUT = ROOT / "Logs" / "net-check"

# NetCheckLog.Header와 같다(테스트가 C# 파일과 맞춰 본다).
LOG_COLUMNS = (
    "wall_time", "clock", "window_s", "frames", "latency_samples", "latency_mean_ms", "latency_max_ms",
    "received", "discarded", "late", "skipped", "reordered", "filled", "depth_mean", "depth_max", "stalled_frames",
    "transit_floor_ms", "playout_delay_ms", "playout_lag_ms",
)

MAX_STALL_SPOTS = 8

RESULT_COLUMNS = (
    "preset", "impairment", "start_wall_time", "seconds", "windows", "latency_samples", "latency_mean_ms",
    "latency_max_ms", "received", "discarded", "late", "lost_estimate", "reordered", "filled", "depth_mean",
    "depth_max", "stalled_frames", "stall_spots_s", "playout_delay_ms", "transit_floor_ms", "playout_lag_ms",
)


def _number(text):
    text = (text or "").strip()
    if not text:
        return None
    try:
        value = float(text)
    except ValueError:
        return None
    return value if math.isfinite(value) else None


def read_log(path):
    """디렉터 로그의 줄들(열 이름 → 숫자 또는 None). 머리 줄이 다르면 ValueError."""
    with Path(path).open(encoding="utf-8", newline="") as f:
        reader = csv.reader(f)
        header = next(reader, None)
        if header is None or tuple(header) != LOG_COLUMNS:
            raise ValueError(f"{path}: 머리 줄이 NetCheckLog.Header와 다르다: {header}")
        rows = []
        for cells in reader:
            if len(cells) != len(LOG_COLUMNS):
                continue  # 끝나다 잘린 줄
            row = {name: _number(cell) for name, cell in zip(LOG_COLUMNS, cells)}
            if row["wall_time"] is None or row["window_s"] is None:
                continue
            rows.append(row)
    return rows


def read_marks(path):
    """표시 (wall_time, action, preset) 목록, 시각 순."""
    marks = []
    with Path(path).open(encoding="utf-8", newline="") as f:
        for record in csv.DictReader(f):
            when = _number(record.get("wall_time"))
            action = (record.get("action") or "").strip()
            if when is None or action not in ("on", "off"):
                continue
            marks.append((when, action, (record.get("preset") or "").strip()))
    marks.sort(key=lambda m: m[0])
    return marks


def segments(rows, marks, settle=5.0, length=None):
    """로그가 덮는 시간 안의 on 표시마다 (프리셋, 시작, 끝). 시작은 표시 + settle, 끝은 다음 표시(또는 로그 끝)."""
    if not rows:
        return []
    log_start = min(r["wall_time"] - r["window_s"] for r in rows)
    log_end = max(r["wall_time"] for r in rows)
    result = []
    for i, (when, action, preset) in enumerate(marks):
        if action != "on" or when >= log_end or (i + 1 < len(marks) and marks[i + 1][0] <= log_start):
            continue
        start = when + settle
        end = marks[i + 1][0] if i + 1 < len(marks) else log_end
        if length is not None:
            end = min(end, start + length)
        if end > start:
            result.append((preset, start, end))
    return result


def _median(values):
    values = [v for v in values if v is not None]
    return statistics.median(values) if values else None


def summarize(rows, preset, start, end, tolerance=1e-3):
    """구간 [start, end] 안에 다 들어간 창을 모은 한 줄(dict). 창이 없으면 None."""
    inside = [r for r in rows
              if r["wall_time"] - r["window_s"] >= start - tolerance and r["wall_time"] <= end + tolerance]
    if not inside:
        return None

    def total(name):
        return int(sum(r[name] or 0 for r in inside))

    samples = total("latency_samples")
    weighted = sum((r["latency_mean_ms"] or 0) * (r["latency_samples"] or 0) for r in inside
                   if r["latency_mean_ms"] is not None)
    maxes = [r["latency_max_ms"] for r in inside if r["latency_max_ms"] is not None]
    frames = total("frames")
    depth_sum = sum((r["depth_mean"] or 0) * (r["frames"] or 0) for r in inside)
    spots = [round(r["wall_time"] - r["window_s"] - start) for r in inside if (r["stalled_frames"] or 0) > 0]
    delay, jitter, loss = net_impair.PRESETS.get(preset, (None, None, None))
    impairment = (f"{delay} ms ±{jitter} ms, 잃음 {loss * 100:g}%" if delay is not None else "알 수 없음")
    return {
        "preset": preset,
        "impairment": impairment,
        "start_wall_time": round(start, 3),
        "seconds": round(sum(r["window_s"] for r in inside), 1),
        "windows": len(inside),
        "latency_samples": samples,
        "latency_mean_ms": round(weighted / samples, 1) if samples else None,
        "latency_max_ms": round(max(maxes), 1) if maxes else None,
        "received": total("received"),
        "discarded": total("discarded"),
        "late": total("late"),
        "lost_estimate": max(0, total("skipped") - total("reordered")),
        "reordered": total("reordered"),
        "filled": total("filled"),
        "depth_mean": round(depth_sum / frames, 2) if frames else None,
        "depth_max": int(max((r["depth_max"] or 0) for r in inside)),
        "stalled_frames": total("stalled_frames"),
        "stall_spots_s": spots,
        "playout_delay_ms": _rounded(_median(r["playout_delay_ms"] for r in inside)),
        "transit_floor_ms": _rounded(_median(r["transit_floor_ms"] for r in inside)),
        "playout_lag_ms": _rounded(_median(r["playout_lag_ms"] for r in inside)),
    }


def _rounded(value, digits=1):
    return None if value is None else round(value, digits)


def build(rows, marks, settle=5.0, length=None):
    """구간마다 요약. 같은 프리셋이 두 번째면 이름에 (2)를 붙인다."""
    results = []
    seen = {}
    for preset, start, end in segments(rows, marks, settle, length):
        summary = summarize(rows, preset, start, end)
        if summary is None:
            continue
        seen[preset] = seen.get(preset, 0) + 1
        if seen[preset] > 1:
            summary["preset"] = f"{preset} ({seen[preset]})"
        results.append(summary)
    return results


def _cell(value):
    if value is None:
        return "—"
    if isinstance(value, list):
        if not value:
            return "없음"
        shown = ", ".join(f"+{v}" for v in value[:MAX_STALL_SPOTS])
        return shown + (" …" if len(value) > MAX_STALL_SPOTS else "")
    return str(value)


def markdown(results, label, conditions):
    head = [f"# 흔들림 확인: {label}", ""]
    head += [f"- {k}: {v}" for k, v in conditions]
    head += ["", "| 프리셋 | 건 흔들림(한 방향) | 잰 시간(s) | 원격 지연 평균(ms) | 최대(ms) | 표본 | 받음 | 버림 | 늦음 | "
                 "잃음(어림) | 순서 바뀜 | 버퍼 깊이 평균 | 최대 | 끊긴 프레임 | 튄 곳 후보(s) | 재생 지연(ms) | "
                 "전송 바닥(ms) | 실제 지연 lag(ms) | 눈에 띄게 튄 곳 |",
             "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | "
             "---: | ---: | ---: | --- |"]
    for r in results:
        cells = [r["preset"], r["impairment"], r["seconds"], r["latency_mean_ms"], r["latency_max_ms"],
                 r["latency_samples"], r["received"], r["discarded"], r["late"], r["lost_estimate"], r["reordered"],
                 r["depth_mean"], r["depth_max"], r["stalled_frames"], r["stall_spots_s"], r["playout_delay_ms"],
                 r["transit_floor_ms"], r["playout_lag_ms"], ""]
        head.append("| " + " | ".join(_cell(c) for c in cells) + " |")
    head += ["", "튄 곳 후보: 입력이 끊긴(Stalled) 프레임이 있던 1초 창의 시작, 구간 시작부터 초. "
                 "\"눈에 띄게 튄 곳\"은 화면을 본 사람이 적는다."]
    return "\n".join(head) + "\n"


def write_csv(path, results):
    with Path(path).open("w", encoding="utf-8", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(RESULT_COLUMNS)
        for r in results:
            writer.writerow([" ".join(str(v) for v in r[c]) if isinstance(r[c], list)
                             else ("" if r[c] is None else r[c]) for c in RESULT_COLUMNS])


def default_device():
    return f"{platform.machine()} / macOS {platform.mac_ver()[0] or platform.release()}"


def main(argv=None, out=print, now=time.time):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--log", default=str(DEFAULT_LOG), help="디렉터의 원격 수치 로그")
    parser.add_argument("--marks", default=str(DEFAULT_MARKS), help="net_impair.py가 남긴 표시")
    parser.add_argument("--settle", type=float, default=5.0, help="표시 뒤 빼는 초(버퍼가 새 길에 맞추는 시간)")
    parser.add_argument("--length", type=float, default=None, help="구간마다 쓰는 최대 초(기본: 다음 표시까지)")
    parser.add_argument("--label", required=True, help="실행 라벨(measurement.md \"조건과 라벨\")")
    parser.add_argument("--device", default=None, help="표 머리의 기기(기본: 이 맥의 CPU와 OS)")
    parser.add_argument("--build", default="맥용 빌드(디렉터) + 에디터 Play(오퍼레이터), 같은 맥",
                        help="표 머리의 빌드 설정")
    parser.add_argument("--out-dir", default=str(DEFAULT_OUT))
    args = parser.parse_args(argv)
    if args.settle < 0 or (args.length is not None and args.length <= 0):
        parser.error("--settle은 0 이상, --length는 0보다 크게 준다")

    try:
        rows = read_log(args.log)
        marks = read_marks(args.marks)
    except (OSError, ValueError) as e:
        out(f"읽지 못했다: {e}")
        return 1
    results = build(rows, marks, args.settle, args.length)
    if not results:
        out(f"표를 만들 구간이 없다: 로그 {len(rows)}줄, 표시 {len(marks)}개. 로그가 덮는 시간 안에 "
            f"'sudo python3 Tools/net_impair.py on <프리셋>'을 했는지, 표시 뒤 {args.settle:g}초보다 오래 돌렸는지 본다.")
        return 1

    span = (datetime.fromtimestamp(rows[0]["wall_time"] - rows[0]["window_s"], timezone.utc).astimezone(),
            datetime.fromtimestamp(rows[-1]["wall_time"], timezone.utc).astimezone())
    conditions = [
        ("기기", args.device or default_device()),
        ("빌드", args.build),
        ("길", "Photon 클라우드 Shared 세션, net_impair.py가 이 맥에서 나가는 Photon UDP에만 흔들림을 건다"),
        ("로그", f"{args.log} ({len(rows)}줄, {span[0]:%Y-%m-%d %H:%M:%S} ~ {span[1]:%H:%M:%S})"),
        ("구간", f"표시 뒤 {args.settle:g}초를 빼고 " + (f"최대 {args.length:g}초" if args.length else "다음 표시까지")),
        ("만든 때", datetime.fromtimestamp(now()).strftime("%Y-%m-%d %H:%M")),
    ]
    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    table = markdown(results, args.label, conditions)
    (out_dir / "results.md").write_text(table, encoding="utf-8")
    write_csv(out_dir / "results.csv", results)
    out(table)
    out(f"표: {out_dir / 'results.md'}, {out_dir / 'results.csv'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
